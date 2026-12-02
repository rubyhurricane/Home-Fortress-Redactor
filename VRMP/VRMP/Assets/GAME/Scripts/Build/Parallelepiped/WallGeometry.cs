// WallGeometry.cs
// Moving one END of a wall while the other end stays welded in place.
//
// This is what a wall being resized by its arrow does, and it is also what a wall joined
// to a moved neighbour has to do. Both need the same three steps — yaw about the fixed
// end so the wall faces the target, set the length so it reaches, then let the wall
// re-seat itself on the floor — and if the two grew their own copies they would drift
// apart. So the maths lives here once.
//
// Ends are numbered the way WallTag exposes them: 0 = EndA (local -Z), 1 = EndB (+Z).

using UnityEngine;
using VRMP.Build.Resize;

namespace VRMP.Build.Parallelepiped
{
    public static class WallGeometry
    {
        public static int OtherEnd(int end) => 1 - end;

        /// <summary>World position of one end of a wall's centreline.</summary>
        public static Vector3 EndPoint(WallTag wall, int end) =>
            end == 0 ? wall.EndA : wall.EndB;

        // --- Contact --------------------------------------------------------------------
        //
        // WHAT A JOINT ACTUALLY IS
        // Two walls are joined where their ends meet along a VERTICAL SEGMENT, not at a
        // point. Treating it as a point (comparing EndA/EndB directly) broke on height
        // changes: those endpoints sit at mid-height, so raising a wall lifted them and the
        // joint read as pulled apart, even though the walls still met over their whole
        // shared height.
        //
        // Splitting the test in two fixes that without going too far the other way. Pure
        // X/Z would be wrong for a multi-storey room — a first-floor wall sits directly
        // above a ground-floor one and would be "joined" to it. So:
        //   horizontally — the ends must be near each other;
        //   vertically   — the walls must actually overlap in world Y.
        // Both must hold.

        /// <summary>
        /// Where and how two wall ends meet: the shared vertical span, plus the horizontal
        /// gap between the ends. <see cref="Touching"/> is the verdict.
        /// </summary>
        public readonly struct Contact
        {
            /// <summary>Horizontal (X/Z) distance between the two ends, in metres.</summary>
            public readonly float HorizontalGap;

            /// <summary>Bottom of the shared vertical span, world Y.</summary>
            public readonly float OverlapBottomY;

            /// <summary>Top of the shared vertical span, world Y.</summary>
            public readonly float OverlapTopY;

            /// <summary>Whether the walls meet at all.</summary>
            public readonly bool Touching;

            /// <summary>Height of the shared span. Zero when they do not overlap.</summary>
            public float OverlapHeight => Mathf.Max(0f, OverlapTopY - OverlapBottomY);

            /// <summary>Mid-height of the contact zone — where a marker belongs.</summary>
            public float OverlapCentreY => (OverlapBottomY + OverlapTopY) * 0.5f;

            public Contact(float horizontalGap, float bottomY, float topY, bool touching)
            {
                HorizontalGap = horizontalGap;
                OverlapBottomY = bottomY;
                OverlapTopY = topY;
                Touching = touching;
            }
        }

        /// <summary>
        /// Measure the contact between one end of <paramref name="a"/> and one end of
        /// <paramref name="b"/>.
        ///
        /// <paramref name="maxGap"/> is the horizontal tolerance; <paramref name="minOverlap"/>
        /// is how much shared height counts as real contact rather than two walls grazing
        /// at a corner (a storey boundary, where one wall's top exactly meets the next
        /// one's bottom, would otherwise register as a joint).
        /// </summary>
        public static Contact Measure(WallTag a, int endA, WallTag b, int endB,
                                      float maxGap, float minOverlap)
        {
            if (a == null || b == null)
                return new Contact(float.PositiveInfinity, 0f, 0f, false);

            Vector3 pa = EndPoint(a, endA);
            Vector3 pb = EndPoint(b, endB);

            // Horizontal only — the whole point of the split. A height change slides these
            // points up and down but must not change this number at all.
            float dx = pa.x - pb.x;
            float dz = pa.z - pb.z;
            float gap = Mathf.Sqrt(dx * dx + dz * dz);

            // The shared vertical span, as an interval intersection.
            float bottom = Mathf.Max(a.BottomY, b.BottomY);
            float top = Mathf.Min(a.TopY, b.TopY);

            bool touching = gap <= maxGap && (top - bottom) >= minOverlap;

            // Walls on different storeys are never touching, however their ends line up. The
            // height test above only covers storeys that do not overlap in Y; a tall wall, or
            // a storey closer than its walls are high, would pass it.
            if (touching && WallDataTag.OnDifferentFloors(a, b)) touching = false;

            return new Contact(gap, bottom, top, touching);
        }

        /// <summary>
        /// Move <paramref name="end"/> of <paramref name="wall"/> to
        /// <paramref name="targetWorld"/>, holding the opposite end exactly where it is.
        ///
        /// Returns false when the target is degenerate (on top of the anchor) or the wall
        /// is unusable, in which case nothing is touched.
        /// </summary>
        /// <summary>
        /// True while a stretch is being applied. Anything that reacts to a wall's
        /// transform changing must sit still during it: StretchEndTo writes localScale and
        /// position, and a reaction that wrote them back would ping-pong with this until
        /// the stack ran out. That is not hypothetical — it crashed a build.
        /// </summary>
        public static bool IsStretching { get; private set; }

        public static bool StretchEndTo(WallTag wall, int end, Vector3 targetWorld,
                                        float minLength, float maxLength)
        {
            if (wall == null) return false;
            if (IsStretching) return false;   // never re-enter

            Transform t = wall.transform;

            int anchorEnd = OtherEnd(end);
            Vector3 anchor = EndPoint(wall, anchorEnd);

            Vector3 to = targetWorld - anchor;
            if (to.sqrMagnitude < 1e-8f) return false;   // target sits on the anchor

            // Horizontally degenerate: the target is directly above or below the anchor, so
            // there is no direction to yaw toward and no length to set. Checked separately
            // from the 3D test above because both the yaw and the length are ground-plane
            // quantities — a purely vertical offset carries no information for either.
            if (to.x * to.x + to.z * to.z < 1e-8f) return false;

            float span = wall.LocalBounds.size.z;
            if (span < 1e-6f) return false;

            IsStretching = true;
            try
            {
                // 1. Yaw about the anchor so the wall's length axis points at the target.
                //    Yaw only — walls are KeepsUpright and must never tilt.
                Vector3 outward = (EndPoint(wall, end) - anchor);
                if (outward.sqrMagnitude > 1e-8f)
                {
                    float turn = ConstrainedRotator.HandAngleAboutAxis(targetWorld, anchor, Vector3.up)
                               - ConstrainedRotator.HandAngleAboutAxis(anchor + outward, anchor, Vector3.up);

                    if (Mathf.Abs(turn) > 1e-4f)
                        ConstrainedRotator.RotateAbout(t, anchor, Quaternion.AngleAxis(turn, Vector3.up));
                }

                // 2. Set the length. The wall's length lives on local Z, and LocalBounds is
                //    the unscaled span, so scale = metres / span.
                //
                //    Measured HORIZONTALLY. A wall is upright and floor-seated, so its
                //    length is a ground-plane distance; taking the full 3D magnitude let a
                //    difference in height leak into it. That was not theoretical — the
                //    target is a neighbour's endpoint at ITS mid-height, so raising one
                //    wall silently lengthened the wall joined to it (12 cm on a 2 m raise).
                Vector3 flat = new Vector3(to.x, 0f, to.z);
                float length = Mathf.Clamp(flat.magnitude, minLength, maxLength);

                // Anchor drift: changing scale moves the pivot, so measure the anchor
                // before and after and translate the difference back out. This is what
                // keeps the fixed end welded regardless of pivot offset or asymmetric
                // bounds.
                Vector3 before = EndPoint(wall, anchorEnd);

                Vector3 s = t.localScale;
                s.z = length / span;
                t.localScale = s;

                t.position += before - EndPoint(wall, anchorEnd);

                // 3. Let the wall re-assert its own rule — a wall snaps its base back onto
                //    the floor for the new pose, exactly as it does while dragged.
                var draggable = wall.GetComponent<Draggable>();
                if (draggable != null)
                    t.position = draggable.ApplyPositionConstraint(t.position);
            }
            finally
            {
                IsStretching = false;
            }

            return true;
        }
    }
}
