// PinState.cs
// Per-object pin (fixation) state, Tinkercad-style. Any number of vertices can be
// pinned; the freedoms shrink as more are pinned:
//
//   0 points  -> free (translate / rotate / scale)
//   1 point   -> rotate around that point + scale FROM that point; no translate
//   2 points  -> rotate around the axis through both; no translate, no scale
//   3+ points -> fully constrained: nothing moves (rotation blocked too)
//
// (There is no separate "fully pinned" flag — full constraint emerges from 3+ pins.
//  This point set will also feed the upcoming edit mode.)
//
// Added automatically by PinController when the first pin is made.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Pin
{
    public class PinState : MonoBehaviour
    {
        [SerializeField] private List<Vector3> _pinnedLocal = new(); // local-space vertices
        [SerializeField] private bool _fullyPinned;                  // whole object locked

        // Every enabled PinState, so the always-on pin indicators (PinIndicators) can draw
        // them without searching the scene each frame.
        private static readonly List<PinState> s_all = new();
        public static IReadOnlyList<PinState> All => s_all;

        private void OnEnable()  { if (!s_all.Contains(this)) s_all.Add(this); }
        private void OnDisable() => s_all.Remove(this);

        public IReadOnlyList<Vector3> PinnedLocal => _pinnedLocal;
        public int PinnedCount => _pinnedLocal.Count;
        public bool FullyPinned => _fullyPinned;
        public bool HasAnyPin => _fullyPinned || _pinnedLocal.Count > 0;

        // --- Freedoms (fully-pinned overrides; otherwise by pinned-point count) ---
        public bool CanTranslate => !_fullyPinned && _pinnedLocal.Count == 0;
        public bool CanRotate    => !_fullyPinned && _pinnedLocal.Count < 3;
        public bool CanScale     => !_fullyPinned && _pinnedLocal.Count <= 1;

        /// <summary>Toggle whole-object lock (trigger on a face/body).</summary>
        public void ToggleFull() => _fullyPinned = !_fullyPinned;

        /// <summary>
        /// How far a queried point may sit from a stored pin and still be the same pin.
        ///
        /// A pin point is the MIDPOINT of a cluster of mesh vertices (see MeshVertexUtil),
        /// so it moves a little whenever the geometry that formed it changes — a wall
        /// gaining an opening, a group gaining a member. An exact-match tolerance (this
        /// was 1e-6, a thousandth of a millimetre) would leave the stored pin orphaned:
        /// invisible to IsPinned, so the marker draws unpinned, and un-clickable, so
        /// TogglePoint adds a SECOND pin a hair away instead of removing the first.
        ///
        /// Expressed in METRES and MEASURED IN WORLD SPACE, exactly like MeshVertexUtil's
        /// merge threshold — and for the same reason. Scaling one scalar into local units
        /// cannot work on a non-uniformly scaled object: on a 4 x 2.5 x 0.15 m wall a
        /// single local tolerance is 5 mm along the length but a fraction of that across
        /// the thickness, so a pin stored on one face would not match the same point
        /// queried from the other.
        ///
        /// A tenth of the merge threshold, so two genuinely distinct pins can never match.
        /// </summary>
        public const float MatchTolerance = 0.005f;

        public bool IsPinned(Vector3 local) => IndexOf(local) >= 0;

        private int IndexOf(Vector3 local)
        {
            // Compared in WORLD space, where the tolerance is a real distance on every
            // axis. Nearest within tolerance, not the first: with a tolerance wider than
            // float noise, "first in range" would depend on insertion order.
            Vector3 world = transform.TransformPoint(local);

            int best = -1;
            float bestSqr = MatchTolerance * MatchTolerance;

            for (int i = 0; i < _pinnedLocal.Count; i++)
            {
                float d = (transform.TransformPoint(_pinnedLocal[i]) - world).sqrMagnitude;
                if (d < bestSqr) { bestSqr = d; best = i; }
            }

            return best;
        }

        /// <summary>Pin/unpin a vertex. Unlimited count.</summary>
        public void TogglePoint(Vector3 local)
        {
            int i = IndexOf(local);
            if (i >= 0) _pinnedLocal.RemoveAt(i);
            else _pinnedLocal.Add(local);
        }

        /// <summary>
        /// Pin a point, leaving it pinned if it already was.
        ///
        /// Not TogglePoint: this is used to COPY pins from elsewhere (a group collecting
        /// its members' pins), where two members contributing the same world point must
        /// end up with it pinned once — toggling would cancel it.
        /// </summary>
        public void AddPoint(Vector3 local)
        {
            if (IndexOf(local) < 0) _pinnedLocal.Add(local);
        }

        /// <summary>
        /// Drop the pinned point at this index. For callers that located a point by their
        /// own rule (a wall matching an end by SIDE rather than by exact position) and so
        /// cannot go back through TogglePoint's position lookup.
        /// </summary>
        public void RemoveAt(int index)
        {
            if (index >= 0 && index < _pinnedLocal.Count) _pinnedLocal.RemoveAt(index);
        }

        /// <summary>Drop every pinned point and the whole-object lock.</summary>
        public void Clear()
        {
            _pinnedLocal.Clear();
            _fullyPinned = false;
        }

        public Vector3 PinnedWorld(int i) => transform.TransformPoint(_pinnedLocal[i]);

        // --- Resize-arrow permissions ------------------------------------------------
        // Used by the resize arrows (VRMP.Build.Resize). Unlike ScaleConstrained below,
        // these DON'T move the object to keep a pin in place — they answer whether the
        // resize is legal at all. A pin is a constraint, not an anchor:
        //
        //   allowed  <=>  the resize would not move any pinned point
        //
        // Pinned points and the anchor coordinate are both in root-local unscaled space,
        // which localScale multiplies — so the test is a plain comparison, and it holds
        // no matter how the object is rotated.

        /// <summary>
        /// May the object be scaled along <paramref name="axis"/> (0=X,1=Y,2=Z) with the
        /// side at <paramref name="anchorLocal"/> held fixed? True only when every pinned
        /// point lies on that anchor plane — anything off it would be dragged along.
        /// </summary>
        public bool AllowsAxisResize(int axis, float anchorLocal, float eps = 1e-4f)
        {
            if (_fullyPinned) return false;

            for (int i = 0; i < _pinnedLocal.Count; i++)
                if (Mathf.Abs(_pinnedLocal[i][axis] - anchorLocal) > eps) return false;

            return true;
        }

        /// <summary>
        /// May the object's radius change (X and Z scaled together about the centre
        /// line)? Radial scaling preserves only points ON that line, so any pin off it
        /// forbids it.
        /// </summary>
        public bool AllowsRadiusResize(float centerX, float centerZ, float eps = 1e-4f)
        {
            if (_fullyPinned) return false;

            for (int i = 0; i < _pinnedLocal.Count; i++)
            {
                var p = _pinnedLocal[i];
                if (Mathf.Abs(p.x - centerX) > eps || Mathf.Abs(p.z - centerZ) > eps) return false;
            }

            return true;
        }

        // --- Constrained operations (used by the stick manipulator) ---

        /// <summary>Yaw rotation respecting the pin freedoms.</summary>
        public void RotateConstrained(float degrees)
        {
            if (!CanRotate) return; // 3+ pins: no rotation

            if (_pinnedLocal.Count == 0)
            {
                transform.Rotate(Vector3.up, degrees, Space.World);
                return;
            }

            if (_pinnedLocal.Count == 1)
            {
                RotateAround(PinnedWorld(0), Vector3.up, degrees);
                return;
            }

            // 2 points: rotate around the axis through both.
            Vector3 a = PinnedWorld(0), b = PinnedWorld(1);
            Vector3 axis = b - a;
            if (axis.sqrMagnitude < 1e-8f) { RotateAround(a, Vector3.up, degrees); return; }
            RotateAround(a, axis.normalized, degrees);
        }

        private void RotateAround(Vector3 point, Vector3 axis, float degrees)
        {
            var rot = Quaternion.AngleAxis(degrees, axis);
            transform.position = rot * (transform.position - point) + point;
            transform.rotation = rot * transform.rotation;
        }

        /// <summary>
        /// Proportional scale respecting the pins: with 1 pinned point the object scales
        /// FROM that point (the point stays put in the world). Returns false if scaling
        /// isn't allowed.
        /// </summary>
        public bool ScaleConstrained(float factor, float minScale, float maxScale)
        {
            if (!CanScale) return false;

            // Clamp the factor so all components stay inside min/max, keeping proportions.
            Vector3 s = transform.localScale * factor;
            float max = Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
            if (max > maxScale) factor *= maxScale / max;
            float min = Mathf.Min(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
            if (min < minScale && min > 1e-6f) factor *= minScale / min;

            if (_pinnedLocal.Count == 1)
            {
                Vector3 p = PinnedWorld(0);
                transform.position = p + (transform.position - p) * factor;
            }

            transform.localScale *= factor;
            return true;
        }
    }
}
