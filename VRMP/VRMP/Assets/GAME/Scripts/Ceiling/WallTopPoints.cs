// WallTopPoints.cs
// Where a WALL's TOP points are — the points a ceiling hangs from.
//
// Deliberately the same shape as WallPinPoints: pure maths over WallTag.LocalBounds,
// no state, no components, no spawned objects. WallPinPoints answers "which points of
// this wall can be fixed"; this answers "which points of this wall can carry a ceiling".
// Neither owns a marker — PinController spawns those for pins, CeilingMarkers for these.
//
// WHY TWO POINTS AND NOT FOUR
// A wall is a box, so its top face has four corners. But a wall is also THIN — the
// builder's default is 10 cm — so the two corners on one end are closer together than
// the player can aim between, exactly the argument WallPinPoints makes for end faces.
// Worse for a ceiling than for a pin: the two corners of an end differ only across the
// wall's thickness, and a ceiling polygon that used them would have 10 cm slivers at
// every room corner.
//
// So a wall offers exactly TWO top points, the centres of the two top edges — one above
// EndA, one above EndB. They sit directly above the points WallTag.EndA/EndB and
// WallPinPoints already speak in (index 0 and 1, local -Z and +Z), so a ceiling vertex,
// a pinned face and a joint all refer to the same end of the same wall.
//
// A CEILING VERTEX IS NOT CACHED FROM THIS. LocalBounds is cached on WallTag and
// invalidated whenever the mesh is rebuilt (cutting an opening does exactly that), so
// these are read fresh each frame — that is what makes a ceiling follow its walls.

using UnityEngine;
using VRMP.Build.Parallelepiped;

namespace VRMP.Ceiling
{
    public static class WallTopPoints
    {
        /// <summary>How many top points a wall offers. Ends only — see the header.</summary>
        public const int CornerCount = 2;

        /// <summary>The wall on this object, or null when it is not a wall.</summary>
        public static WallTag WallOf(Transform t) =>
            t != null ? t.GetComponent<WallTag>() : null;

        /// <summary>Is this a corner index a wall actually has?</summary>
        public static bool IsValidCorner(int corner) => corner >= 0 && corner < CornerCount;

        /// <summary>
        /// Local-space centre of one TOP edge. <paramref name="corner"/> is 0 (above
        /// EndA, -Z) or 1 (above EndB, +Z), matching WallTag, WallPinPoints and the
        /// joint registry.
        ///
        /// Mirrors WallPinPoints.EndFaceLocal with the Y extent added, which is the
        /// same move WallBuilder.BaseY makes in the other direction to find the floor.
        /// </summary>
        public static Vector3 TopLocal(WallTag wall, int corner)
        {
            Bounds b = wall.LocalBounds;
            float sign = corner == 0 ? -1f : 1f;
            return b.center + new Vector3(0f, b.extents.y, sign * b.extents.z);
        }

        /// <summary>
        /// World position of one top point.
        ///
        /// TransformPoint rather than position + rotation*offset*scale, so the
        /// WorldPivot parent and any off-centre bounds are both handled — the same
        /// reason WallTag.EndPoint uses it.
        /// </summary>
        public static Vector3 TopWorld(WallTag wall, int corner) =>
            wall.transform.TransformPoint(TopLocal(wall, corner));

        /// <summary>Both top points, in world space.</summary>
        public static void FillWorldPoints(WallTag wall, System.Collections.Generic.List<Vector3> into)
        {
            into.Clear();
            if (wall == null) return;

            for (int i = 0; i < CornerCount; i++)
                into.Add(TopWorld(wall, i));
        }

        /// <summary>
        /// Which top point of this wall is nearest to a world position, and how far.
        /// Returns -1 when the wall is unusable.
        /// </summary>
        public static int NearestCorner(WallTag wall, Vector3 world, out float distance)
        {
            distance = float.MaxValue;
            if (wall == null) return -1;

            int best = -1;
            for (int i = 0; i < CornerCount; i++)
            {
                float d = (TopWorld(wall, i) - world).sqrMagnitude;
                if (d < distance) { distance = d; best = i; }
            }

            distance = Mathf.Sqrt(distance);
            return best;
        }
    }
}
