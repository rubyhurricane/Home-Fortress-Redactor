// AirSampler.cs
// THE ONLY PLACE THE FLYING GRID QUERIES PHYSICS. Two questions, both answered here so the
// fill and the brush cannot disagree about them:
//
//   SampleColumn — which vertical gaps of free air does this XZ column hold?
//   ProbeLink    — at which heights can a flyer cross from one column to the next?
//
// GAPS COME FROM TWO RAYS, NOT FROM "FLOOR, THEN A RAY UP".
// The obvious version — find each floor, cast up from it for the ceiling — is wrong in a
// way that is invisible until a mob flies through a wall. A column whose centre lies INSIDE
// a 0.1 m wall finds the floor slab under the wall (a different collider, front-facing),
// casts up from inside the wall, sees only the wall's backfaces (queriesHitBackfaces is
// off), hits nothing and reports open sky. A phantom gap of sky inside solid masonry.
//
// One ray down from the top collects every UP-facing surface (floors); one ray up from the
// bottom collects every DOWN-facing surface (ceilings). The wall's own underside sits on the
// slab at the slab's height, so the phantom gap comes out zero tall and is dropped. A window
// in the same wall gives sill (up-facing, seen by the down ray) and lintel (down-facing,
// seen by the up ray) — a real gap, which is exactly the window.
//
// ⚠ A ONE-SIDED FLOOR IS INVISIBLE TO THE UP RAY, SO THE NEXT FLOOR CAPS A GAP TOO.
// A storey from floor mode is a single-sided mesh (FloorMeshBuilder: no skirt, no underside)
// and queriesHitBackfaces is off, so the ceiling ray never sees the second floor from below.
// The gap of the first floor then ran straight through it to the sky, overlapping the second
// floor's own gap. Three things broke with it:
//   - links joined downstairs to upstairs through the floor;
//   - the brush aimed at the second floor matched the first floor's node, which "contained" it;
//   - the hover posts stood through the slab.
// So every gap also ends at the next distinct floor above it. That is always physically
// true: an up-facing surface is the top of something solid, and air cannot rise through it.
// Where the solid's underside IS seen (a box slab, a double-sided ceiling sheet), that
// ceiling is lower and wins anyway. Ceiling sheets (CeilingSurface) were made double-sided
// for the same reason; floors were not, because their collider re-cooks on every stroke.
//
// LINKS USE OVERLAP, NOT CASTS.
// A box cast that starts inside a collider ignores it, and a corridor between two column
// centres 0.1 m apart routinely starts inside a 0.1 m wall. An overlap box spanning the
// whole corridor touches the wall's faces wherever it starts. It is as wide as the flyer, so
// the same test also rejects windows the flyer would not fit through, and keeps every link
// a body's radius off the walls.
//
// WHERE THE FULL CORRIDOR IS BLOCKED, IT IS SUBDIVIDED — halves, recursively, down to the
// slice step. An open room costs one query; a wall with a window costs a handful, and only
// for the links that actually cross it.
//
// ⚠ WHEN SEVERAL CLEAR RUNS SURVIVE, THE ONE AT CRUISING HEIGHT WINS, NOT THE TALLEST. The
// corridor is a flyer wide, so two open-sky columns beside a roof edge see the roof slice
// their corridor in two: floor-to-roof below, roof-to-sky above. "Tallest" picked the run
// ABOVE the roof — every link along the edge jumped five metres up, the floor grid showed a
// two-column hole there, and a flyer following it would have climbed over the roof to move
// ten centimetres. The run containing (or nearest to) PreferredHeight above the floor is the
// crossing a flyer actually makes; ties go to the taller run.
//
// A FLYER KEEPS GroundClearance OFF THE FLOOR — its body, not just a skin. A crossing starts
// that high above the higher of the two floors, so anything lower than that between two
// columns (a threshold, a cable, a low box) never touches the corridor: the flyer passes over
// it, where a walker would have to step. And a gap counts only if the flyer fits ABOVE the
// clearance, so the space under a bed is not air a drone flies through. Ceilings keep the
// plain skin.

using UnityEngine;

namespace VRMP.Navigation
{
    public static class AirSampler
    {
        public struct Settings
        {
            /// <summary>Layers that are room geometry. Explicit, never ~0.</summary>
            public LayerMask Mask;

            /// <summary>Top and bottom of the volume, world Y. The top is "the sky".</summary>
            public float Top;
            public float Bottom;

            /// <summary>Flyer diameter, metres. Gaps and bands shorter than this are
            /// dropped, and link corridors are this wide.</summary>
            public float AgentSize;

            /// <summary>Kept off floors and ceilings so a corridor resting on the floor does
            /// not overlap the floor itself.</summary>
            public float Skin;

            /// <summary>Smallest vertical slice a blocked corridor is subdivided to.</summary>
            public float SliceStep;

            public float CellSize;

            /// <summary>Height above the higher floor at which a crossing is preferred when
            /// the corridor holds several clear runs. 0 = DefaultPreferredHeight.</summary>
            public float PreferredHeight;

            /// <summary>How far the flyer's body stays above any floor, metres — see the
            /// header. Below Skin counts as Skin.</summary>
            public float GroundClearance;
        }

        public const float DefaultPreferredHeight = 1.2f;
        public const float DefaultGroundClearance = 0.2f;

        private static float FloorMargin(in Settings s) => Mathf.Max(s.GroundClearance, s.Skin);

        /// <summary>One vertical gap of free air.</summary>
        public struct Gap
        {
            public float Floor;
            public float Ceil;
            public bool OpenSky;
        }

        private const int MaxHits = 32;
        private static readonly RaycastHit[] _hits = new RaycastHit[MaxHits];
        private static readonly Collider[] _overlaps = new Collider[16];

        private static readonly float[] _floors = new float[MaxHits + 1];
        private static readonly float[] _ceils = new float[MaxHits];

        // Which collider each floor / ceiling came from — see the zero-thickness rule in
        // SampleColumn. Sorted together with the heights.
        private static readonly int[] _floorIds = new int[MaxHits + 1];
        private static readonly int[] _ceilIds = new int[MaxHits];

        /// <summary>
        /// The collider that blocked the most recent failed link probe, or null. Read by the
        /// brush and the fill to log WHAT cut a link — "these two nodes should connect and
        /// do not" is unanswerable from the picture alone.
        /// </summary>
        public static Collider LastBlocker { get; private set; }

        // Surfaces steeper than this count as walls and bound nothing vertically.
        private const float FacingLimit = 0.1f;

        /// <summary>Physics queries since the last reset — the fill's progress counter.</summary>
        public static int QueryCount { get; private set; }

        public static void ResetQueryCount() => QueryCount = 0;

        // --- Columns --------------------------------------------------------------------

        /// <summary>
        /// Every gap of free air in the column at (x, z), lowest first. Returns how many were
        /// written into <paramref name="into"/>.
        ///
        /// ⚠ PIVOT SPACE IN AND OUT — see NavSpace. (x, z) and Top/Bottom are pivot-local;
        /// the rays run in world and the heights come back local. The pivot only translates,
        /// yaws and scales uniformly, so world up is still local up.
        /// </summary>
        public static int SampleColumn(float x, float z, in Settings s, Gap[] into)
        {
            float span = Mathf.Max(0.01f, s.Top - s.Bottom) * NavSpace.Scale;

            // Floors: up-facing surfaces, from a ray going down.
            QueryCount++;
            int n = Physics.RaycastNonAlloc(NavSpace.ToWorld(new Vector3(x, s.Top, z)), Vector3.down,
                                            _hits, span, s.Mask, QueryTriggerInteraction.Ignore);
            int floors = 0;
            for (int i = 0; i < n; i++)
            {
                if (_hits[i].normal.y < FacingLimit) continue;
                if (NavSampler.IsIgnored(_hits[i].collider)) continue;
                _floorIds[floors] = _hits[i].colliderInstanceID;
                _floors[floors++] = NavSpace.ToLocal(_hits[i].point).y;
            }

            // Ceilings: down-facing surfaces, from a ray going up.
            QueryCount++;
            n = Physics.RaycastNonAlloc(NavSpace.ToWorld(new Vector3(x, s.Bottom, z)), Vector3.up,
                                        _hits, span, s.Mask, QueryTriggerInteraction.Ignore);
            int ceils = 0;
            for (int i = 0; i < n; i++)
            {
                if (_hits[i].normal.y > -FacingLimit) continue;
                if (NavSampler.IsIgnored(_hits[i].collider)) continue;
                _ceilIds[ceils] = _hits[i].colliderInstanceID;
                _ceils[ceils++] = NavSpace.ToLocal(_hits[i].point).y;
            }

            // Nothing underfoot: the bottom of the volume stands in for a floor, so a flyer
            // can still cross a column that has no ground inside the volume.
            if (floors == 0)
            {
                _floorIds[floors] = 0;
                _floors[floors++] = s.Bottom;
            }

            // RaycastNonAlloc does not sort.
            Sort(_floors, _floorIds, floors);
            Sort(_ceils, _ceilIds, ceils);

            // The flyer has to fit above the clearance, not merely between floor and ceiling.
            float minHeight = FloorMargin(s) + s.AgentSize + s.Skin;
            int written = 0;
            float lastFloor = float.MinValue;

            for (int f = 0; f < floors && written < into.Length; f++)
            {
                float floor = _floors[f];

                // A double-sided sheet or two touching colliders report the same floor twice.
                if (floor - lastFloor < 0.005f) continue;
                lastFloor = floor;

                // The first ceiling at or above this floor. The small allowance is what
                // catches a wall's underside sitting exactly on the slab — see the header.
                float ceil = s.Top;
                bool sky = true;
                for (int c = 0; c < ceils; c++)
                {
                    if (_ceils[c] < floor - 0.005f) continue;

                    // ⚠ A ZERO-THICKNESS SHEET IS NOT ITS OWN CEILING. Ceiling panels are
                    // double-sided colliders with no volume, so the roof's top (a floor) and
                    // its underside (a ceiling) are the same collider at the same height —
                    // and the gap above every roof came out zero tall and vanished. A wall
                    // standing on a slab looks the same in heights but is TWO colliders, and
                    // that case must stay zero tall (the phantom gap in the header).
                    if (_ceilIds[c] == _floorIds[f] && _ceils[c] - floor < 0.005f) continue;

                    ceil = _ceils[c];
                    sky = false;
                    break;
                }

                // ⚠ THE NEXT FLOOR UP CAPS THIS GAP TOO — see "A ONE-SIDED FLOOR" in the
                // header. Something solid stands under every up-facing surface, so the air
                // can never rise past it; when its underside was seen, the ceiling above is
                // already lower and this changes nothing.
                for (int up = f + 1; up < floors; up++)
                {
                    if (_floors[up] - floor < 0.005f) continue;   // the same surface twice
                    if (_floors[up] < ceil)
                    {
                        ceil = _floors[up];
                        sky = false;
                    }
                    break;
                }

                if (ceil - floor < minHeight) continue;

                into[written].Floor = floor;
                into[written].Ceil = ceil;
                into[written].OpenSky = sky;
                written++;
            }

            return written;
        }

        private static void Sort(float[] a, int[] ids, int n)
        {
            for (int i = 1; i < n; i++)
            {
                float v = a[i];
                int id = ids[i];
                int j = i - 1;
                while (j >= 0 && a[j] > v)
                {
                    a[j + 1] = a[j];
                    ids[j + 1] = ids[j];
                    j--;
                }
                a[j + 1] = v;
                ids[j + 1] = id;
            }
        }

        // --- Links ----------------------------------------------------------------------

        /// <summary>
        /// Can a flyer cross from the column centred at (ax, az) to its neighbour in
        /// direction (dx, dz), given both gaps? Returns the clear band at cruising height —
        /// see the header for why not the tallest.
        /// </summary>
        public static bool ProbeLink(float ax, float az, int dx, int dz,
                                     float floorA, float ceilA, float floorB, float ceilB,
                                     in Settings s, out float bandLo, out float bandHi)
        {
            bandLo = bandHi = 0f;
            LastBlocker = null;

            float lo = Mathf.Max(floorA, floorB) + FloorMargin(s);
            float hi = Mathf.Min(ceilA, ceilB) - s.Skin;
            if (hi - lo < s.AgentSize) return false;

            float r = s.AgentSize * 0.5f;
            float alongHalf = s.CellSize * 0.5f + r;

            var centreXZ = new Vector2(ax + dx * s.CellSize * 0.5f, az + dz * s.CellSize * 0.5f);
            var halfXZ = dx != 0 ? new Vector2(alongHalf, r) : new Vector2(r, alongHalf);

            float bestLo = 0f, bestHi = 0f;
            float runLo = float.NaN;

            float preferred = s.PreferredHeight > 0f ? s.PreferredHeight : DefaultPreferredHeight;
            _preferredY = Mathf.Clamp(Mathf.Max(floorA, floorB) + preferred, lo, hi);

            // Walk clear sub-ranges bottom-up, merging adjacent ones into runs.
            Subdivide(lo, hi, centreXZ, halfXZ, in s, ref runLo, ref bestLo, ref bestHi);

            if (bestHi - bestLo < s.AgentSize) return false;

            bandLo = bestLo;
            bandHi = bestHi;
            return true;
        }

        // _runEnd: top of the clear run currently being extended. _preferredY: the cruising
        // height runs are judged against. Static scratch — the sampler is single-threaded by
        // construction (it only ever runs on the main thread).
        private static float _runEnd;
        private static float _preferredY;

        /// <summary>Is the run [lo, hi] a better crossing than the best so far? Too short
        /// to fly through never is; otherwise nearer the cruising height, then taller.</summary>
        private static bool BetterRun(float lo, float hi, float bestLo, float bestHi, float minHeight)
        {
            if (hi - lo < minHeight) return false;
            if (bestHi - bestLo < minHeight) return true;

            float d = _preferredY < lo ? lo - _preferredY : _preferredY > hi ? _preferredY - hi : 0f;
            float bd = _preferredY < bestLo ? bestLo - _preferredY : _preferredY > bestHi ? _preferredY - bestHi : 0f;

            if (d < bd - 0.001f) return true;
            if (d > bd + 0.001f) return false;
            return hi - lo > bestHi - bestLo;
        }

        private static void Subdivide(float lo, float hi, Vector2 centreXZ, Vector2 halfXZ,
                                      in Settings s, ref float runLo,
                                      ref float bestLo, ref float bestHi)
        {
            bool clear = IsClear(lo, hi, centreXZ, halfXZ, s);

            if (clear)
            {
                // Extend the current run if it reaches this range, else start a new one.
                if (float.IsNaN(runLo) || lo - _runEnd > 0.001f) runLo = lo;
                _runEnd = hi;

                if (BetterRun(runLo, _runEnd, bestLo, bestHi, s.AgentSize))
                {
                    bestLo = runLo;
                    bestHi = _runEnd;
                }
                return;
            }

            // Blocked, and already as thin as we care about: this slice breaks the run.
            if (hi - lo <= s.SliceStep)
            {
                runLo = float.NaN;
                return;
            }

            float mid = (lo + hi) * 0.5f;
            Subdivide(lo, mid, centreXZ, halfXZ, in s, ref runLo, ref bestLo, ref bestHi);
            Subdivide(mid, hi, centreXZ, halfXZ, in s, ref runLo, ref bestLo, ref bestHi);
        }

        private static bool IsClear(float lo, float hi, Vector2 centreXZ, Vector2 halfXZ, in Settings s)
        {
            QueryCount++;

            // Pivot-local corridor → a world box turned with the room (NavSpace).
            var centre = NavSpace.ToWorld(new Vector3(centreXZ.x, (lo + hi) * 0.5f, centreXZ.y));
            var half = new Vector3(halfXZ.x, (hi - lo) * 0.5f, halfXZ.y) * NavSpace.Scale;

            int n = Physics.OverlapBoxNonAlloc(centre, half, _overlaps, NavSpace.Rotation,
                                               s.Mask, QueryTriggerInteraction.Ignore);

            for (int i = 0; i < n; i++)
            {
                if (NavSampler.IsIgnored(_overlaps[i])) continue;
                LastBlocker = _overlaps[i];
                return false;
            }

            return true;
        }
    }
}
