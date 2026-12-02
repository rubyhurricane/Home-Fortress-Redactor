// NavSampler.cs
// One column of downward rays at an XZ position, returning every surface something could
// stand on. THE ONLY PLACE IN THE NAVIGATION SYSTEM THAT RAYCASTS.
//
// Concentrating it here is not tidiness. The tests below — slope, headroom, wall
// clearance — are the entire definition of "walkable" in this project, and the previous
// iteration lost a full device build to having two of them disagree. One function, one
// answer, used by both the flood fill and the brush.
//
// EVERY HIT IN THE COLUMN, NOT THE FIRST.
// A ray that stops at the first hit cannot see the ground under a bridge, and that single
// limitation is most of what made a voxel heightfield wrong for this room. RaycastNonAlloc
// returns the lot; the caller decides which layers it cares about.
//
// WHY A RAY BEATS A VOXEL HERE
// Walls in this project are 0.1 m thick and ceiling panels are double-sided sheets of
// zero thickness. To a voxel grid the first is unreliable (solid only when it aligns) and
// the second is degenerate (no volume at all, so "above" and "below" are the same cell).
// To a ray both are ordinary targets. That is the whole argument for this rewrite.

using UnityEngine;

namespace VRMP.Navigation
{
    public static class NavSampler
    {
        /// <summary>One walkable surface found in a column.</summary>
        public struct Sample
        {
            public Vector3 Point;
            public Vector3 Normal;
        }

        public struct Settings
        {
            /// <summary>Colliders that count as ground or obstruction. Set EXPLICITLY —
            /// a ~0 default sweeps up runtime-spawned children, which this project has
            /// been bitten by repeatedly.</summary>
            public LayerMask Mask;

            /// <summary>Steepest surface still worth standing on, in degrees.</summary>
            public float MaxSlope;

            /// <summary>Clearance something needs above a surface, in metres.</summary>
            public float AgentHeight;

            /// <summary>How far from a wall a surface must stay, in metres. 0 disables
            /// the test.</summary>
            public float AgentRadius;

            /// <summary>Height above the surface the wall-clearance rays are cast from.
            /// SEPARATE from AgentHeight, and that separation is a bug fix: derived from
            /// the agent it was 0.1 m here (agents are 0.2 m tall), which is below the
            /// floor brush's own 0.18 m terracing — so every ray hit the ground it stood
            /// on and every sample was rejected as "next to a wall".</summary>
            public float ClearanceProbeHeight;

            /// <summary>Top and bottom of the column to search, in world Y.</summary>
            public float ColumnTop;
            public float ColumnBottom;

            /// <summary>
            /// Keep only the HIGHEST walkable surface in the column rather than all of
            /// them.
            ///
            /// The column is only a step or so tall, so anything it finds is a candidate
            /// for the same place to stand — and when two surfaces overlap that closely,
            /// the one on top is the one something would actually rest on. A thin rug
            /// over a floor should give one point, not two stacked a centimetre apart.
            ///
            /// Off when genuinely separate levels have to be told apart in one query,
            /// which the flood fill does not need: it discovers a bridge from the bridge,
            /// not from the ground underneath.
            /// </summary>
            public bool TopmostOnly;
        }

        // Sized for a column through several storeys with room to spare. Static because
        // this is called hundreds of thousands of times per fill and must not allocate.
        private const int MaxHits = 32;
        private static readonly RaycastHit[] _hits = new RaycastHit[MaxHits];

        // A second buffer for the headroom and clearance probes, so they never overwrite
        // the column results the caller is still iterating.
        private static readonly RaycastHit[] _probeHits = new RaycastHit[MaxHits];

        // --- The player is not navigation geometry ---------------------------------------
        //
        // ⚠ THE RIG AND AVATAR CARRY FIVE COLLIDERS ON LAYER 0, which the source mask has
        // to include because loose scenery lives there too. So rays hit the player's own
        // body: the fill seeded points in mid-air above their head, and the brush paints
        // the player's shoulders when they look down.
        //
        // Excluding by layer is not an option — it would take Default out entirely.
        // Instead the player's colliders are collected once and skipped by identity,
        // which is exact and costs one reference comparison per hit.

        private static readonly System.Collections.Generic.HashSet<Collider> _ignored = new();
        private static int _ignoredFrame = -1;

        /// <summary>
        /// Refresh the set of colliders that are the player rather than the room.
        ///
        /// Rebuilt at most once per frame: the rig's collider list does not change
        /// mid-frame, and a fill calls SampleColumn thousands of times in one.
        /// </summary>
        private static void RefreshIgnored()
        {
            if (_ignoredFrame == Time.frameCount) return;
            _ignoredFrame = Time.frameCount;

            _ignored.Clear();

            var rig = VRMP.Net.XRRigReference.Instance;
            if (rig == null) return;

            // From the rig ROOT, not the head: the body, hands and any avatar colliders
            // hang off the same hierarchy, and catching only the head would leave the
            // rest of the player solid to navigation.
            var root = rig.transform.root;
            if (root == null) return;

            foreach (var c in root.GetComponentsInChildren<Collider>(true))
                if (c != null) _ignored.Add(c);
        }

        /// <summary>
        /// Is this collider part of the player rather than the room?
        ///
        /// Shared with AirSampler so both grids skip the player's body by the same rule —
        /// two copies of this set would be two chances for them to disagree.
        /// </summary>
        internal static bool IsIgnored(Collider c)
        {
            RefreshIgnored();
            return _ignored.Count > 0 && _ignored.Contains(c);
        }

        /// <summary>Rays cast since the last ResetRayCount. The progress display reads
        /// this; it is the number the player watches during a fill.</summary>
        public static int RayCount { get; private set; }

        public static void ResetRayCount() => RayCount = 0;

        /// <summary>
        /// Cast one column and write every walkable surface into <paramref name="results"/>.
        /// Returns how many were written.
        ///
        /// The caller owns the buffer so this allocates nothing. Extra hits beyond the
        /// buffer are dropped rather than growing it — a column with more than a handful
        /// of walkable layers is not a case worth paying for on every other column.
        ///
        /// ⚠ PIVOT SPACE IN AND OUT — see NavSpace. The column (x, z, ColumnTop/Bottom) is
        /// in pivot space, the rays are cast in world, and every returned point and normal
        /// is converted back. This is the one place the ground grid touches physics, so it
        /// is the one place that needs to know the room can be moved.
        /// </summary>
        public static int SampleColumn(float localX, float localZ, in Settings s, Sample[] results)
        {
            RayCount++;

            float scale = NavSpace.Scale;
            var origin = NavSpace.ToWorld(new Vector3(localX, s.ColumnTop, localZ));
            float distance = Mathf.Max(0.01f, s.ColumnTop - s.ColumnBottom) * scale;

            // Report to the visualiser BEFORE filtering, so a ray that hit something
            // unwalkable shows as blocked rather than silently vanishing — "why is there
            // no point here" is exactly the question it exists to answer.
            //
            // Gated on IsListening so the whole thing costs nothing when switched off: a
            // fill casts ~1000 rays a frame and must not pay for a disabled overlay.
            bool report = NavRayDebugDraw.IsListening;

            RefreshIgnored();

            int count = Physics.RaycastNonAlloc(origin, Vector3.down, _hits, distance,
                                                s.Mask, QueryTriggerInteraction.Ignore);

            if (count == 0 && report)
                NavRayDebugDraw.Report(origin, origin + Vector3.down * distance,
                                       NavRayDebugDraw.Outcome.Miss);

            if (count >= MaxHits)
                Debug.LogWarning($"[NavSampler] {MaxHits} colliders stacked at " +
                                 $"({origin.x:F2}, {origin.z:F2}); deeper layers are dropped. " +
                                 "RaycastNonAlloc does not sort, so which ones survive is " +
                                 "not meaningful.");

            float cosLimit = Mathf.Cos(s.MaxSlope * Mathf.Deg2Rad);
            int written = 0;

            for (int i = 0; i < count && written < results.Length; i++)
            {
                var hit = _hits[i];

                // The player is not somewhere to stand — see RefreshIgnored. Skipped
                // silently rather than reported as blocked: a body walking through the
                // room is not an obstruction the navigation data should record.
                if (_ignored.Count > 0 && _ignored.Contains(hit.collider)) continue;

                // Too steep to stand on. Walls are rejected here, which is why nothing
                // downstream needs a separate "is this a wall" test.
                //
                // NOT Mathf.Abs on the dot: a bridge deck's UNDERSIDE reports a downward
                // normal and is not somewhere to stand. Taking the absolute value would
                // accept it — and "navmesh on the underside of the bridge" is precisely
                // the bug that killed the previous approach.
                if (Vector3.Dot(hit.normal, Vector3.up) < cosLimit)
                {
                    if (report)
                        NavRayDebugDraw.Report(origin, hit.point,
                                               NavRayDebugDraw.Outcome.Blocked);
                    continue;
                }

                if (!HasHeadroom(hit.point, s, scale) || !HasClearance(hit.point, s, scale))
                {
                    if (report)
                        NavRayDebugDraw.Report(origin, hit.point,
                                               NavRayDebugDraw.Outcome.Blocked);
                    continue;
                }

                if (report)
                    NavRayDebugDraw.Report(origin, hit.point,
                                           NavRayDebugDraw.Outcome.Walkable);

                // ⚠ HIGHEST, NOT FIRST.
                //
                // RaycastNonAlloc does NOT sort its results — it fills the buffer in
                // whatever order the physics broadphase produced, so _hits[0] is not the
                // topmost surface and "take the first" would pick an arbitrary one. The
                // comparison has to be on the actual height.
                // Back into pivot space — the grid never sees a world coordinate.
                var localPoint = NavSpace.ToLocal(hit.point);
                var localNormal = NavSpace.DirToLocal(hit.normal);

                if (s.TopmostOnly)
                {
                    if (written == 0 || localPoint.y > results[0].Point.y)
                    {
                        results[0].Point = localPoint;
                        results[0].Normal = localNormal;
                        written = 1;
                    }
                    continue;
                }

                results[written].Point = localPoint;
                results[written].Normal = localNormal;
                written++;
            }

            return written;
        }

        /// <summary>
        /// Is there room to stand here?
        ///
        /// Started slightly above the surface so the ray does not immediately re-hit the
        /// very ground it is standing on.
        /// </summary>
        private static bool HasHeadroom(Vector3 point, in Settings s, float scale)
        {
            // World point, pivot-unit lengths: scaled to world here.
            float skin = 0.02f * scale;
            float needed = s.AgentHeight * scale - skin;
            if (needed <= 0f) return true;

            RayCount++;

            // The array form, not the boolean one: a plain Raycast cannot tell us WHICH
            // collider it hit, and the player standing on this very spot would count as a
            // ceiling. Their own body must not make the ground they are standing on
            // unwalkable.
            int n = Physics.RaycastNonAlloc(point + Vector3.up * skin, Vector3.up,
                                            _probeHits, needed, s.Mask,
                                            QueryTriggerInteraction.Ignore);

            for (int i = 0; i < n; i++)
                if (!_ignored.Contains(_probeHits[i].collider)) return false;

            return true;
        }

        /// <summary>
        /// Is this far enough from a wall?
        ///
        /// Four horizontal rays rather than a sphere cast: a sphere cast from a point ON
        /// the ground immediately hits that ground, and lifting it clear introduces its
        /// own tuning. Four rays at a known height answer the question directly.
        ///
        /// A hit on a shallow surface is NOT a wall — it is the ground continuing upward,
        /// which the slope test already judged. Rejecting it here would carve the mesh off
        /// every ramp.
        /// </summary>
        private static bool HasClearance(Vector3 point, in Settings s, float scale)
        {
            if (s.AgentRadius <= 0f) return true;

            var at = point + Vector3.up * (Mathf.Max(s.ClearanceProbeHeight, 0.01f) * scale);
            float cosLimit = Mathf.Cos(s.MaxSlope * Mathf.Deg2Rad);

            for (int i = 0; i < 4; i++)
            {
                // Along the ROOM's axes, so the probes line up with walls built on them.
                Vector3 dir = NavSpace.DirToWorld(i switch
                {
                    0 => Vector3.forward,
                    1 => Vector3.back,
                    2 => Vector3.left,
                    _ => Vector3.right,
                });

                RayCount++;

                int n = Physics.RaycastNonAlloc(at, dir, _probeHits, s.AgentRadius * scale,
                                                s.Mask, QueryTriggerInteraction.Ignore);

                for (int h = 0; h < n; h++)
                {
                    // Same reasoning as the headroom test: the player's own legs are not
                    // a wall, and standing still while the fill runs must not carve a
                    // hole in the navigation around their feet.
                    if (_ignored.Contains(_probeHits[h].collider)) continue;

                    // A shallow surface is the ground continuing upward, which the slope
                    // test already judged. Rejecting it here would carve the mesh off
                    // every ramp.
                    if (Vector3.Dot(_probeHits[h].normal, Vector3.up) < cosLimit)
                        return false;
                }
            }

            return true;
        }
    }
}
