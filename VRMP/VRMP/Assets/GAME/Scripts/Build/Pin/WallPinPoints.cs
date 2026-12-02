// WallPinPoints.cs
// Where a WALL's pin points are, and what a pinned one means.
//
// A wall is not pinned by its corners. It stands on the floor and only ever yaws about a
// vertical axis (DraggableWall.KeepsUpright), so the eight corners offer eight ways to
// express two states — and the four corners of one end face all mean the same thing:
// "this end does not move". Worse, they are only ever a wall-thickness apart, which on a
// 10 cm wall is closer than the player can aim between.
//
// So a wall gets exactly TWO pin points, one at the centre of each vertical END FACE.
// They are the same ends the joint system already speaks in — WallTag.EndA/EndB, index
// 0 and 1 — so a pinned face and a joint refer to the same thing and the solver can ask
// about one while acting on the other.
//
// WHY THIS REUSES PinState'S POINT LIST rather than adding a bool per end:
// every consumer already reads PinnedLocal, and the freedom table in PinState already
// says the right thing once the points are the end centres —
//   1 pinned end  -> "rotate about that point, no translate": rotate about the fixed end.
//   2 pinned ends -> "rotate about the axis through both": that axis is horizontal and a
//                    wall never tilts, so the wall is effectively locked.
// The rule "a pinned face blocks moving but still allows resizing" also falls out of
// PinState.AllowsAxisResize unchanged: growing the wall from the pinned end anchors ON
// the pinned point, so it is allowed; growing it from the free end is not.

using UnityEngine;
using VRMP.Build.Parallelepiped;

namespace VRMP.Build.Pin
{
    public static class WallPinPoints
    {
        /// <summary>The wall on this object, or null when it is not a wall.</summary>
        public static WallTag WallOf(Transform t) =>
            t != null ? t.GetComponent<WallTag>() : null;

        public static bool IsWall(Transform t) => WallOf(t) != null;

        /// <summary>
        /// Local-space centre of one end face. <paramref name="end"/> is 0 (EndA, -Z) or
        /// 1 (EndB, +Z), matching WallTag and the joint registry.
        /// </summary>
        public static Vector3 EndFaceLocal(WallTag wall, int end)
        {
            Bounds b = wall.LocalBounds;
            float sign = end == 0 ? -1f : 1f;
            return b.center + new Vector3(0f, 0f, sign * b.extents.z);
        }

        /// <summary>The two end-face centres, in the wall's local space.</summary>
        public static void FillLocalPoints(WallTag wall, System.Collections.Generic.List<Vector3> into)
        {
            into.Clear();
            if (wall == null) return;

            into.Add(EndFaceLocal(wall, 0));
            into.Add(EndFaceLocal(wall, 1));
        }

        /// <summary>
        /// Is this end of the wall pinned?
        ///
        /// Asked of the pin points rather than of a flag, so it stays true however the pin
        /// was made — including one lifted onto a group and pushed back down again.
        ///
        /// Matched by WHICH SIDE the stored point is on, not by its exact position. The
        /// end-face centre is derived from LocalBounds, and those are recomputed whenever
        /// the mesh is rebuilt — cutting an opening does exactly that. An exact match
        /// would silently drop the pin the moment a window was put in the wall. A pinned
        /// point on the -Z half means "end 0 is pinned" no matter where along that half
        /// it sits, which is the whole content of the claim.
        /// </summary>
        public static bool IsEndPinned(WallTag wall, int end)
        {
            if (wall == null) return false;

            var pin = wall.GetComponent<PinState>();
            if (pin == null) return false;

            if (pin.FullyPinned) return true;

            float mid = wall.LocalBounds.center.z;
            var pts = pin.PinnedLocal;

            for (int i = 0; i < pts.Count; i++)
            {
                bool onEndA = pts[i].z <= mid;
                if ((end == 0) == onEndA) return true;
            }

            return false;
        }

        /// <summary>Is either end pinned (or the whole wall)?</summary>
        public static bool AnyEndPinned(WallTag wall) =>
            IsEndPinned(wall, 0) || IsEndPinned(wall, 1);

        /// <summary>
        /// Pin or unpin one end of a wall, carrying the change to every wall joined at
        /// that end.
        ///
        /// A JOINT IS ONE POINT SHARED BY SEVERAL WALLS. Fixing it on one wall and not on
        /// its neighbour is not a state the geometry can be in: the neighbour would still
        /// be free to drag that shared corner away, which either tears the joint apart or
        /// — through WallJointSolver — drags the "pinned" wall along with it. The player
        /// pinned a corner of the room, not a property of one wall, so every wall meeting
        /// there is pinned together.
        ///
        /// Unpinning propagates for the same reason: leaving a lone neighbour pinned would
        /// keep the corner fixed after the player had visibly released it.
        /// </summary>
        public static void ToggleEndWithNeighbours(WallTag wall, int end)
        {
            if (wall == null) return;

            bool pinNow = !IsEndPinned(wall, end);

            SetEndPinned(wall, end, pinNow);

            var data = wall.GetComponent<WallDataTag>();
            if (data == null) return;

            int joint = data.JointFor(end);
            if (joint == 0) return;   // a free end: nothing shares it

            var members = WallJointRegistry.Members(joint);
            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                if (m == null || m == data || m.Wall == null) continue;

                int mEnd = m.EndAtJoint(joint);
                if (mEnd < 0) continue;

                SetEndPinned(m.Wall, mEnd, pinNow);
            }
        }

        /// <summary>Pin or unpin one end face, without touching the other end.</summary>
        public static void SetEndPinned(WallTag wall, int end, bool pinned)
        {
            if (wall == null) return;

            var pin = wall.GetComponent<PinState>();

            if (!pinned)
            {
                if (pin == null) return;

                // Remove whatever point represents this end, wherever it sits on that
                // half — IsEndPinned matches by side, so unpinning must too, or a point
                // that has drifted with the bounds would be left behind.
                float midOut = wall.LocalBounds.center.z;
                var ptsOut = pin.PinnedLocal;

                for (int i = ptsOut.Count - 1; i >= 0; i--)
                {
                    bool onEndA = ptsOut[i].z <= midOut;
                    if ((end == 0) == onEndA) pin.RemoveAt(i);
                }
                return;
            }

            if (pin == null) pin = wall.gameObject.AddComponent<PinState>();
            if (IsEndPinned(wall, end)) return;

            pin.AddPoint(EndFaceLocal(wall, end));
        }
    }
}
