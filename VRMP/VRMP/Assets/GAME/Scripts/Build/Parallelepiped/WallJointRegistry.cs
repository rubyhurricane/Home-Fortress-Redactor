// WallJointRegistry.cs
// Which walls meet at which joint.
//
// A "joint" is a point where the ends of N walls coincide. It is not a scene object: it
// has nothing to draw, grab or delete, and giving it a GameObject would mean a second
// class of saved thing that RoomSaveManager's PlacedBlockTag sweep cannot see. It is just
// an id, and this maps id -> members.
//
// WHY IDS AND NOT REFERENCES
// The openings feature already learned this: OpeningRect gained a stable Uid because
// list indices silently pointed at the wrong hole once an earlier one was deleted. Direct
// WallTag references would fail the same way, and harder — RoomSaveManager.Load destroys
// every block and instantiates fresh ones, so any reference saved to disk is meaningless
// by definition. An id survives the round trip.
//
// Membership lives here rather than on the walls so that deactivating a wall
// (DeleteBlockCommand deactivates rather than destroys) suspends its membership without
// touching its data — undo re-enables the wall and its joints come back with it.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Parallelepiped
{
    public static class WallJointRegistry
    {
        private static readonly Dictionary<int, List<WallDataTag>> _byJoint = new();
        private static readonly List<WallDataTag> _empty = new();

        private static int _nextJointId = 1;   // 0 means "no joint"
        private static int _nextWallUid = 1;   // 0 means "unset"

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            _byJoint.Clear();
            _nextJointId = 1;
            _nextWallUid = 1;
        }

        /// <summary>Wipe every joint. Called when a room is cleared or loaded.</summary>
        public static void Clear() => _byJoint.Clear();

        // --- Ids ---------------------------------------------------------------------

        public static int NewJointId() => _nextJointId++;

        public static int NewWallUid() => _nextWallUid++;

        /// <summary>
        /// Keep the counters ahead of ids restored from a save, so a wall built after a
        /// load cannot be handed an id that already belongs to a restored one.
        /// </summary>
        public static void ReserveIds(int wallUid, int jointId)
        {
            if (wallUid >= _nextWallUid) _nextWallUid = wallUid + 1;
            if (jointId >= _nextJointId) _nextJointId = jointId + 1;
        }

        // --- Membership ---------------------------------------------------------------

        public static IReadOnlyList<WallDataTag> Members(int jointId) =>
            jointId != 0 && _byJoint.TryGetValue(jointId, out var list) ? list : _empty;

        public static void AddMember(int jointId, WallDataTag wall)
        {
            if (jointId == 0 || wall == null) return;

            if (!_byJoint.TryGetValue(jointId, out var list))
            {
                list = new List<WallDataTag>(4);
                _byJoint[jointId] = list;
            }
            if (!list.Contains(wall)) list.Add(wall);
        }

        public static void RemoveMember(int jointId, WallDataTag wall)
        {
            if (jointId == 0 || wall == null) return;
            if (_byJoint.TryGetValue(jointId, out var list)) list.Remove(wall);
        }

        // --- Joining ------------------------------------------------------------------

        /// <summary>
        /// Join one wall's end to another's, creating a joint or extending an existing one.
        /// Any number of walls may meet at a joint, so if either end already belongs to
        /// one, both are folded into it rather than a second joint being created.
        /// </summary>
        public static int Join(WallDataTag a, int endA, WallDataTag b, int endB)
        {
            if (a == null || b == null || a == b) return 0;

            int existing = a.JointFor(endA);
            if (existing == 0) existing = b.JointFor(endB);

            int joint = existing != 0 ? existing : NewJointId();

            Attach(a, endA, joint);
            Attach(b, endB, joint);
            return joint;
        }

        /// <summary>Put one end of a wall into a joint, leaving whatever it was in before.</summary>
        public static void Attach(WallDataTag wall, int end, int jointId)
        {
            if (wall == null || jointId == 0) return;

            int prev = wall.JointFor(end);
            if (prev == jointId) return;
            if (prev != 0) RemoveMember(prev, wall);

            wall.SetJoint(end, jointId);
            if (wall.isActiveAndEnabled) AddMember(jointId, wall);
        }

        /// <summary>Detach one end of a wall from whatever joint it was in.</summary>
        public static void Detach(WallDataTag wall, int end)
        {
            if (wall == null) return;

            int prev = wall.JointFor(end);
            if (prev == 0) return;

            RemoveMember(prev, wall);
            wall.SetJoint(end, 0);
        }

        /// <summary>
        /// Cut every joint that ties walls on DIFFERENT floors together. Returns how many wall
        /// ends were detached.
        ///
        /// Such joints exist in rooms saved before the magnet knew about storeys: a wall built
        /// directly under or over another snapped to it in plan. They must go BEFORE WeldAll,
        /// which would otherwise drag the two walls onto one shared point.
        ///
        /// Within a mixed joint the floor with the most members is kept and the rest leave it.
        /// Walls that do not know their floor are never touched.
        /// </summary>
        public static int DetachCrossStorey()
        {
            int cut = 0;
            var ids = new List<int>(_byJoint.Keys);

            for (int k = 0; k < ids.Count; k++)
            {
                int id = ids[k];
                var members = new List<WallDataTag>(_byJoint[id]);

                VRMP.Floor.FloorLevel keep = null;
                int keepCount = 0;
                for (int i = 0; i < members.Count; i++)
                {
                    var f = members[i] != null ? members[i].Floor : null;
                    if (f == null) continue;

                    int count = 0;
                    for (int j = 0; j < members.Count; j++)
                        if (members[j] != null && members[j].Floor == f) count++;

                    if (count > keepCount) { keep = f; keepCount = count; }
                }
                if (keep == null) continue;

                for (int i = 0; i < members.Count; i++)
                {
                    var m = members[i];
                    if (m == null || m.Floor == null || m.Floor == keep) continue;

                    int end = m.EndAtJoint(id);
                    if (end < 0) continue;

                    Detach(m, end);
                    cut++;
                }
            }
            return cut;
        }

        // --- Re-welding after a load ---------------------------------------------------

        /// <summary>
        /// Pull every restored joint's members back onto one shared point.
        ///
        /// WHY THIS IS NEEDED AT ALL
        /// A save stores each wall's position/rotation/scale as JSON floats, and endpoints
        /// are not stored — they are recomputed as TransformPoint(centre ± extents.z). So a
        /// rounding error in the rotation or the length scale is multiplied by HALF THE
        /// WALL'S LENGTH on the way back out. Two ends that were welded to the same point
        /// when saved come back a few millimetres — on a long wall, a few centimetres —
        /// apart.
        ///
        /// That gap is invisible, and it stays harmless right up until the player grabs the
        /// wall: DraggableWall.OnGrabbed calls BreakSeparated, which measures exactly this
        /// distance and, past BreakDistance, concludes the player pulled the joint apart and
        /// deletes it. The connection was destroyed by the save/load round trip, not by
        /// anything the player did.
        ///
        /// Snapping the ends together on load closes the gap while the bookkeeping is still
        /// known-good, so the geometry and the joint records agree from the first frame.
        /// Call once after a room load, when every wall has been spawned and every
        /// JointA/JointB restored.
        /// </summary>
        public static void WeldAll()
        {
            // Length limits match the solver's: this is the same operation, just driven by
            // a load instead of a drag.
            const float MinLength = 0.1f;
            const float MaxLength = 30f;

            foreach (var pair in _byJoint)
            {
                var members = pair.Value;
                if (members == null || members.Count < 2) continue;

                // The weld target is the AVERAGE of the members' ends, not the first
                // member's. Picking one member would move every other wall to it, so a
                // wall's saved pose would depend on dictionary order; averaging spreads the
                // (tiny) correction and is order-independent.
                //
                // HORIZONTAL ONLY. A joint is a vertical line, so walls of different heights
                // are legitimately joined while their end points sit at different Y — each
                // at its own mid-height. Averaging Y would invent a target at no wall's mid
                // height and drag every member toward it, and StretchEndTo cannot move a
                // wall vertically anyway (it yaws and scales along Z), so the correction
                // would never converge.
                float sumX = 0f, sumZ = 0f;
                int n = 0;

                for (int i = 0; i < members.Count; i++)
                {
                    var m = members[i];
                    if (m == null || !m.isActiveAndEnabled || m.Wall == null) continue;

                    int end = m.EndAtJoint(pair.Key);
                    if (end < 0) continue;

                    Vector3 p = WallGeometry.EndPoint(m.Wall, end);
                    sumX += p.x;
                    sumZ += p.z;
                    n++;
                }

                if (n < 2) continue;   // nothing to weld together

                float targetX = sumX / n, targetZ = sumZ / n;

                for (int i = 0; i < members.Count; i++)
                {
                    var m = members[i];
                    if (m == null || !m.isActiveAndEnabled || m.Wall == null) continue;

                    int end = m.EndAtJoint(pair.Key);
                    if (end < 0) continue;

                    Vector3 mine = WallGeometry.EndPoint(m.Wall, end);

                    // Already close enough that no correction is worth making — avoids
                    // nudging walls that round-tripped cleanly. Horizontal, to match the
                    // target: this wall keeps its own end Y.
                    float dx = mine.x - targetX, dz = mine.z - targetZ;
                    if (dx * dx + dz * dz < 1e-8f) continue;

                    // Target carries THIS wall's own end height, so the stretch is purely
                    // horizontal and the wall stays at the height the player gave it.
                    WallGeometry.StretchEndTo(m.Wall, end,
                                              new Vector3(targetX, mine.y, targetZ),
                                              MinLength, MaxLength);
                }
            }
        }

        // --- Geometric validity -------------------------------------------------------
        //
        // A joint is bookkeeping; the walls are geometry. Nothing stopped the two from
        // disagreeing: pull a wall's end away with a resize arrow and the ends visibly
        // separate, but JointA/JointB stay set — so the next grab-drag had the solver
        // yank the neighbour back onto a connection the player had already broken on
        // screen. The registry now checks that the ends are still where the joint claims
        // before anything acts on it.

        /// <summary>
        /// How far two ends may drift apart HORIZONTALLY and still count as joined, in
        /// metres. Generous on purpose: a joint must survive floor re-seating and the
        /// sub-millimetre drift of a stretch, and only break when the player has clearly
        /// pulled the ends apart.
        ///
        /// Horizontal because a joint is a vertical line, not a point — see
        /// WallGeometry.Measure. Comparing full 3D distance meant that simply RAISING a
        /// wall moved its end points (they sit at mid-height) and severed the joint, which
        /// is the bug this split fixes.
        /// </summary>
        public const float BreakDistance = 0.25f;

        /// <summary>
        /// How much shared height two walls need before they count as connected.
        ///
        /// Guards the multi-storey case: without it, a ground-floor wall and the wall
        /// directly above it on the next storey pass the horizontal test and would be
        /// treated as joined, so raising the lower one would drag the upper one sideways.
        /// Small enough that any genuine overlap qualifies, large enough that walls merely
        /// stacked end-to-end at a storey boundary do not.
        /// </summary>
        public const float MinVerticalOverlap = 0.05f;

        /// <summary>
        /// Drop this end's joint if its wall no longer meets the others there. Returns
        /// true when the joint was broken.
        ///
        /// A joint with only one member left is not broken — it is just waiting for the
        /// rest, which is the normal state while a neighbour is deactivated by an undone
        /// delete.
        /// </summary>
        public static bool BreakIfSeparated(WallDataTag wall, int end)
        {
            if (wall == null || wall.Wall == null) return false;

            int joint = wall.JointFor(end);
            if (joint == 0) return false;

            var members = Members(joint);
            bool sawOther = false;

            // The member this wall is coming apart FROM, so the break can be announced at
            // both ends rather than only at the departing wall's. When several members
            // remain, the nearest one is the partner the player was visibly connected to.
            WallDataTag partner = null;
            int partnerEnd = -1;
            float partnerGap = float.PositiveInfinity;

            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                if (m == null || m == wall || !m.isActiveAndEnabled || m.Wall == null) continue;

                int mEnd = m.EndAtJoint(joint);
                if (mEnd < 0) continue;

                sawOther = true;

                var contact = WallGeometry.Measure(wall.Wall, end, m.Wall, mEnd,
                                                   BreakDistance, MinVerticalOverlap);

                // Still touching at least one member: the joint stands. A T-junction is
                // held together by whichever walls still meet, not by all of them.
                if (contact.Touching) return false;

                if (contact.HorizontalGap < partnerGap)
                {
                    partnerGap = contact.HorizontalGap;
                    partner = m;
                    partnerEnd = mEnd;
                }
            }

            if (!sawOther) return false;   // nothing to be separated from

            // Break BOTH sides.
            //
            // Detaching only the dragged wall left every partner still pointing at the
            // joint, and that is not inert: the partner's own BreakIfSeparated then finds
            // an empty member list, takes the "nothing to be separated from" exit above and
            // keeps its stale id — so grabbing the OTHER wall resurrected the connection.
            // (Worse, WallDataTag.OnEnable re-adds itself from JointA/JointB, so a
            // deactivate/undo cycle would rebuild the joint outright.)
            //
            // Only for a simple two-wall pair: a junction of three or more is left intact,
            // since its remaining legs still meet each other.
            // Announce WHERE the connection died before the records are erased. Once Detach
            // runs, the joint is gone from the registry and nothing can reconstruct the
            // place it used to be — so any visual that wants to mark the spot has to be
            // handed it here. Positions only: the registry knows nothing about rendering.
            //
            // BOTH ends, at FLOOR level. Reporting one point meant the break marker appeared
            // on only one of the two walls, and EndPoint's Y is the end face's centre — i.e.
            // the wall's mid-height — so it also floated well above the ground. Each end is
            // dropped to its own wall's underside, which is where the player reads a joint.
            if (JointBroken != null)
            {
                Vector3 mineEnd = WallGeometry.EndPoint(wall.Wall, end);
                Vector3 mine = new Vector3(mineEnd.x, wall.Wall.BottomY, mineEnd.z);

                // A lone member has no partner end to mark; both halves then sit on this
                // wall's end rather than inventing a second position.
                Vector3 theirs = mine;
                if (partner != null && partnerEnd >= 0 && partner.Wall != null)
                {
                    Vector3 pEnd = WallGeometry.EndPoint(partner.Wall, partnerEnd);
                    theirs = new Vector3(pEnd.x, partner.Wall.BottomY, pEnd.z);
                }

                JointBroken.Invoke(mine, theirs);
            }

            DetachAbandonedPartner(joint, wall);

            Detach(wall, end);
            return true;
        }

        /// <summary>
        /// Raised when a joint is broken, with the two world points where the ends that came
        /// apart now sit — the departing wall's end first, its former partner's second. Both
        /// are at their own wall's FLOOR level, not the end face's centre.
        ///
        /// Two points, not one: a break is something that happens BETWEEN two walls, and a
        /// single point can only ever mark one of them.
        ///
        /// Exists because a break is DESTRUCTIVE and immediate: by the next frame the joint
        /// is no longer in the registry, so a visualiser polling the registry can never show
        /// that a connection has just been lost. Subscribers must be tolerant of being
        /// called mid-drag and several times in one frame (both ends can break at once).
        /// </summary>
        public static event System.Action<Vector3, Vector3> JointBroken;

        // Domain reload safety: a static event survives entering Play mode in the editor and
        // would otherwise keep calling into destroyed objects from the previous run.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetEvents() => JointBroken = null;

        /// <summary>
        /// Clean up the side of the joint the departing wall is leaving behind.
        ///
        /// Only meaningful for a SIMPLE two-wall connection: there the lone partner is left
        /// pointing at a joint with no one else in it, and that stale id is what let the
        /// broken connection come back. It is detached too, so both records agree.
        ///
        /// A real junction (three or more walls) is left completely alone — its remaining
        /// legs still meet each other, and pulling one wall away must not dismantle the
        /// rest of the junction.
        /// </summary>
        private static void DetachAbandonedPartner(int joint, WallDataTag leaving)
        {
            if (!_byJoint.TryGetValue(joint, out var list)) return;

            WallDataTag only = null;
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                if (m == null || m == leaving) continue;
                if (only != null) return;   // 3+ members: a junction, not a pair
                only = m;
            }

            if (only == null) return;

            int end = only.EndAtJoint(joint);
            if (end >= 0) Detach(only, end);
        }

        /// <summary>Check both ends of a wall. Returns true if either joint broke.</summary>
        public static bool BreakSeparated(WallDataTag wall)
        {
            if (wall == null) return false;
            bool a = BreakIfSeparated(wall, 0);
            bool b = BreakIfSeparated(wall, 1);
            return a || b;
        }
    }
}
