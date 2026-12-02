// OpeningMarker.cs
// A selectable stand-in for one opening, spawned only while the opening-edit toggle is
// on. It is what the player actually points at, selects, resizes and deletes — the hole
// itself is just absence of mesh and cannot be clicked.
//
// A marker exists for EVERY opening, framed or not: a bare hole must be editable too,
// which is why this is generated rather than reusing the frame prefab.
//
// Its collider is deliberately THICKER than the wall so it protrudes from both faces —
// otherwise the wall's own surface would win the raycast and you could never hit the
// opening.
//
// THE RECT IS THE TRUTH, THE MARKER IS A VIEW.
// Resizing drives the marker's transform (ResizeController scales it like any object),
// but the transform is read back into the OpeningRect and then immediately overwritten
// from whatever the rect actually became. So a rejected resize — one that would overlap
// a neighbour or shrink below the minimum — simply refuses to grow, instead of letting
// the marker drift away from the hole it represents.

using UnityEngine;
using VRMP.Core;

namespace VRMP.Build.Openings
{
    [DisallowMultipleComponent]
    public class OpeningMarker : MonoBehaviour
    {
        /// <summary>The wall this marker belongs to.</summary>
        public WallOpenings Wall { get; private set; }

        /// <summary>Stable identity of the opening — survives list reordering.</summary>
        public int Uid { get; private set; }

        /// <summary>Current list position of the opening, or -1 if it is gone.</summary>
        public int OpeningIndex => Wall != null ? Wall.IndexOfUid(Uid) : -1;

        public bool IsValid => Wall != null && OpeningIndex >= 0;

        // Rect captured when a resize drag began, so the undo entry knows where it started.
        private OpeningRect _rectAtDragStart;
        private bool _wasResizing;

        public void Bind(WallOpenings wall, int uid)
        {
            Wall = wall;
            Uid = uid;
        }

        // --- Pose ---------------------------------------------------------------------

        /// <summary>
        /// Put the marker where its opening is. All in LOCAL space: the marker is a child
        /// of the wall, so the wall's rotation, world pivot and non-uniform scale are
        /// handled for free — the same reasoning as WallOpenings' frame placement.
        /// </summary>
        public void SetPoseFromRect()
        {
            using var guard = VRMP.Core.RecursionGuard.Enter("OpeningMarker.SetPoseFromRect");
            if (guard.TooDeep) return;

            int i = OpeningIndex;
            if (i < 0) return;

            var o = Wall.Openings[i];
            Bounds b = Wall.PristineBounds;
            o.GetSpan(Wall.LengthMetres, Wall.HeightMetres,
                      out float z0, out float z1, out float y0, out float y1);

            transform.localPosition = new Vector3(
                b.center.x,
                Mathf.Lerp(b.min.y, b.max.y, (y0 + y1) * 0.5f),
                Mathf.Lerp(b.min.z, b.max.z, (z0 + z1) * 0.5f));
            transform.localRotation = Quaternion.identity;

            float pad = Wall.MarkerThicknessPad;
            transform.localScale = new Vector3(
                b.size.x * (1f + pad * 2f),          // proud of both wall faces
                Mathf.Max(1e-4f, b.size.y * (y1 - y0)),
                Mathf.Max(1e-4f, b.size.z * (z1 - z0)));
        }

        /// <summary>
        /// Invert SetPoseFromRect: derive what the opening would be if it matched the
        /// marker's current transform.
        ///
        /// WORKS IN EDGE SPACE, NOT CENTRE+SIZE — this is what keeps a resize honest.
        /// The player's expectation is "the edge I am not dragging does not move", and
        /// centre+size cannot express that: OpeningRect.ClampedInto preserves the size and
        /// slides the centre, so clamping an overshoot at one end drags the other end
        /// along with it. Worse, the clamped pose is written back to the transform, and
        /// next frame ResizeController measures its anchor from that moved transform while
        /// still comparing against the offset it captured at drag start — so the error
        /// compounds and the hole runs away symmetrically.
        ///
        /// The fix: take the anchored edge from the STORED rect (authoritative, and never
        /// round-tripped through floats, so it cannot creep), and clamp only the edge
        /// actually being dragged. The candidate then arrives already legal, which makes
        /// ClampedInto a no-op instead of a corrective force.
        /// </summary>
        private bool TryReadRectFromTransform(out OpeningRect rect)
        {
            rect = default;
            int i = OpeningIndex;
            if (i < 0) return false;

            rect = Wall.Openings[i];          // keep Kind / DefId / Frame / Uid
            Bounds b = Wall.PristineBounds;

            float lengthM = Wall.LengthMetres, heightM = Wall.HeightMetres;

            Vector3 lp = transform.localPosition;
            Vector3 ls = transform.localScale;

            // 1. Read the transform as normalized edges (the true inverse of the pose).
            float halfY = 0.5f * ls.y / Mathf.Max(1e-6f, b.size.y);
            float halfZ = 0.5f * ls.z / Mathf.Max(1e-6f, b.size.z);
            float cy = Mathf.InverseLerp(b.min.y, b.max.y, lp.y);
            float cz = Mathf.InverseLerp(b.min.z, b.max.z, lp.z);

            float y0 = cy - halfY, y1 = cy + halfY;
            float z0 = cz - halfZ, z1 = cz + halfZ;

            // 2. Pin the anchored edge to where the opening actually is right now.
            var resize = GameContext.Get<VRMP.Build.Resize.ResizeController>();
            if (resize != null && resize.TryGetDragHandle(out int axis, out float sign))
            {
                rect.GetSpan(lengthM, heightM, out float pz0, out float pz1,
                             out float py0, out float py1);

                if (axis == 2)                                   // along the wall (length)
                {
                    if (sign > 0f) { z0 = pz0; z1 = Mathf.Min(z1, 1f); }
                    else           { z1 = pz1; z0 = Mathf.Max(z0, 0f); }

                    if (z1 < z0) z1 = z0;                        // dragged past the anchor
                }
                else if (axis == 1)                              // up the wall (height)
                {
                    // Doors look like they should fight ClampedInto's "sill welded to the
                    // floor" rule, but they don't: a door has no -Y handle (see
                    // WallOpenings.CreateMarker), so dragging its head anchors y0 — which
                    // for a door is already 0. The reconstructed centre then equals hy
                    // exactly, which is what ClampedInto would assign anyway.
                    if (sign > 0f) { y0 = py0; y1 = Mathf.Min(y1, 1f); }
                    else           { y1 = py1; y0 = Mathf.Max(y0, 0f); }

                    if (y1 < y0) y1 = y0;
                }
                // axis 0 (thickness) has no handles on a marker — an opening always goes
                // straight through its wall.
            }

            // 3. Back to the stored representation.
            rect.CenterZ = (z0 + z1) * 0.5f;
            rect.CenterY = (y0 + y1) * 0.5f;
            rect.WidthM  = (z1 - z0) * lengthM;
            rect.HeightM = (y1 - y0) * heightM;

            return true;
        }

        // --- Resize write-back ----------------------------------------------------------

        private void LateUpdate()   // after ResizeController.Update has moved us
        {
            if (!IsValid) return;

            // The wall itself is being stretched by a joint right now. Writing a rect back
            // from a transform that is mid-flight would fight the stretch and re-trigger
            // it — leave the marker alone until the wall settles.
            if (VRMP.Build.Parallelepiped.WallGeometry.IsStretching) return;

            bool resizing = IsBeingResized();

            if (resizing && !_wasResizing)
            {
                int startIdx = OpeningIndex;                      // drag began
                if (startIdx < 0) return;
                _rectAtDragStart = Wall.Openings[startIdx];
            }

            if (resizing)
            {
                if (TryReadRectFromTransform(out OpeningRect candidate) &&
                    Wall.ValidateExcluding(Uid, candidate, out _))
                {
                    // Live: this runs on every frame of the drag, so the wall's
                    // collider is cooked once when the drag settles, not 60 times a second.
                    Wall.SetRect(OpeningIndex, candidate, live: true);
                }
            }

            // Authoritative: whether the candidate was applied, clamped or rejected, the
            // marker goes back onto its hole.
            SetPoseFromRect();

            _wasResizing = resizing;
        }

        private bool IsBeingResized()
        {
            var resize = GameContext.Get<VRMP.Build.Resize.ResizeController>();
            return resize != null && resize.DragTarget == transform;
        }

        /// <summary>
        /// Called by ResizeController instead of recording a ScaleCommand. A marker's
        /// transform is a view, so restoring it would not restore the hole — the undo
        /// entry has to carry the OpeningRect itself.
        /// </summary>
        public void RecordResizeUndo()
        {
            int i = OpeningIndex;
            if (i < 0) return;

            var to = Wall.Openings[i];
            if (SameRect(_rectAtDragStart, to)) return;    // nothing actually changed

            var cmd = new VRMP.Build.Commands.ResizeOpeningCommand(
                Wall, Uid, _rectAtDragStart, to);

            GameContext.Get<VRMP.Core.Undo.UndoManager>()?.Record(cmd);
        }

        private static bool SameRect(OpeningRect a, OpeningRect b) =>
            Mathf.Approximately(a.CenterY, b.CenterY) &&
            Mathf.Approximately(a.CenterZ, b.CenterZ) &&
            Mathf.Approximately(a.WidthM,  b.WidthM)  &&
            Mathf.Approximately(a.HeightM, b.HeightM);
    }
}
