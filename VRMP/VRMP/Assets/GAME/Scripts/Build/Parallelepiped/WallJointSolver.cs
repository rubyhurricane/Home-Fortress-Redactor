// WallJointSolver.cs
// Keeps joined walls joined while one of them is dragged.
//
// When a wall moves, every other wall sharing a joint with it STRETCHES: the end at the
// joint follows, the far end stays exactly where it was. That rule is the player's
// stated expectation, and it is also the termination condition — it is why propagation
// stops at depth 1 rather than rippling through the whole structure. If a neighbour's far
// end moved too, the rule would be broken by definition.
//
// A closed room still works: drag the north wall and east/west stretch to follow its two
// ends, while the south wall is untouched. Every joint still has all its members' ends
// coincident, because the only ends that moved were the two that were told to follow.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Parallelepiped
{
    public static class WallJointSolver
    {
        [Tooltip("Length limits applied while a neighbour is stretched by a joint.")]
        private const float MinLength = 0.1f;

        // Deliberately more generous than the resize arrow's limit: pulling an arrow is a
        // deliberate hand motion, whereas this is a consequence the player did not aim at,
        // and clamping it early would visibly tear the joint apart.
        private const float MaxLength = 30f;

        private static bool _busy;

        /// <summary>
        /// Pull every wall joined to <paramref name="moved"/> back onto its joints.
        /// Call AFTER the moved wall has finished being positioned this frame.
        /// </summary>
        public static void PropagateFrom(WallDataTag moved)
        {
            if (moved == null || moved.Wall == null) return;

            // Re-entrancy guard: stretching a neighbour moves it, and anything that
            // reacted to that by propagating again would recurse without end.
            if (_busy) return;
            _busy = true;

            try
            {
                for (int end = 0; end < 2; end++)
                {
                    int joint = moved.JointFor(end);
                    if (joint == 0) continue;

                    Vector3 target = WallGeometry.EndPoint(moved.Wall, end);
                    var members = WallJointRegistry.Members(joint);

                    for (int i = 0; i < members.Count; i++)
                    {
                        var m = members[i];
                        if (m == null || m == moved) continue;
                        if (!m.isActiveAndEnabled || m.Wall == null) continue;

                        // Two hands can drag two joined walls at once; neither should
                        // overwrite what the other's hand is doing.
                        var drag = m.GetComponent<Draggable>();
                        if (drag != null && drag.IsBeingDragged) continue;

                        // A wall joined to the SAME moving wall at BOTH of its ends is a
                        // degenerate two-wall loop: satisfying one joint necessarily breaks
                        // the other, so it would oscillate. Leave it alone.
                        if (SharesBothEndsWith(m, moved))
                        {
                            WarnDegenerate(m);
                            continue;
                        }

                        int mEnd = m.EndAtJoint(joint);
                        if (mEnd < 0) continue;

                        // A PINNED END DOES NOT FOLLOW. Without this, a pin could be
                        // defeated by dragging a wall JOINED to the pinned one: the drag
                        // never touched the pinned wall, so nothing checked its pins, and
                        // the stretch below moved the very end the player had fixed.
                        //
                        // StretchEndTo pivots about the OPPOSITE end, so the two ends are
                        // not symmetric here:
                        //   moving end pinned  -> refuse; that end must not move.
                        //   anchor end pinned  -> fine; it is the point being pivoted
                        //                         about, and it stays exactly where it is.
                        // That is also what makes "a pinned face blocks moving but still
                        // allows resizing" true for the joint case as well as the arrows.
                        if (VRMP.Build.Pin.WallPinPoints.IsEndPinned(m.Wall, mEnd)) continue;

                        WallGeometry.StretchEndTo(m.Wall, mEnd, target, MinLength, MaxLength);
                    }
                }
            }
            finally
            {
                _busy = false;
            }
        }

        // True when both of this wall's ends sit on joints belonging to the same other wall.
        private static bool SharesBothEndsWith(WallDataTag wall, WallDataTag other)
        {
            if (wall.JointA == 0 || wall.JointB == 0) return false;

            bool aShared = wall.JointA == other.JointA || wall.JointA == other.JointB;
            bool bShared = wall.JointB == other.JointA || wall.JointB == other.JointB;
            return aShared && bShared;
        }

        // Once per wall, not once per frame — this runs inside a drag loop.
        private static readonly HashSet<int> _warned = new();

        private static void WarnDegenerate(WallDataTag wall)
        {
            if (!_warned.Add(wall.GetInstanceID())) return;
            Debug.LogWarning(
                $"[VRMP] '{wall.name}' is joined to the same wall at both ends — a two-wall " +
                "loop cannot satisfy both joints at once, so it is left where it is.");
        }
    }
}
