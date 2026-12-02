// NavFloodFill.cs
// Grows the navigation grid outward from under the player, a slice of work per frame.
//
// INCREMENTAL, AND THAT IS THE WHOLE DESIGN.
// The previous generation ran in one blocking call, overran the input gate's 30 s timeout
// and unfroze the game with nothing to show for it. Here Step() is called once per frame
// with a time budget, the game stays at full rate throughout, and the player can watch the
// ray counter move and cancel if it is going somewhere silly.
//
// ⚠ IT DELIBERATELY DOES NOT TAKE InputGate.TakeHold.
// The old code did, and its own header called that the only thing standing between a stuck
// bake and a soft-locked headset. A fill that runs for seconds while the game is fully
// interactive must not hold the global gate — doing so makes the cancel button unpressable,
// which defeats the point of being cancellable at all. The controller excludes brush input
// while filling instead: scoped exclusion, not a global lock.
//
// TERMINATION — two different conditions, and conflating them is the classic bug:
//
//   _visited is keyed on the XZ COLUMN. It means "a ray has already been cast down here",
//   which is what makes "no point is re-tested" true and bounds the total ray count at
//   exactly the number of reachable columns.
//
//   grid.Contains is keyed on the full 3D CELL. It means "this layer at this XZ is already
//   recorded". One column can yield ground, a bridge over it and a balcony over that from
//   a single ray — three points, one ray.
//
// The fill ends when the frontier drains. Because _visited only grows and every enqueue
// follows a successful Add, each column is rayed at most once, so draining is monotonic
// and no "did anything change this pass" heuristic is needed.

using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace VRMP.Navigation
{
    public sealed class NavFloodFill
    {
        public enum Status
        {
            Idle,
            Running,
            Done,
            Aborted,
        }

        // EIGHT-WAY for spreading, FOUR-WAY for passability (NavGrid). Two different
        // questions: the fill asks "where else might there be ground", where diagonals
        // spread faster and match how something moves; passability asks "is this part of a
        // continuous surface", where a diagonal height difference is not a step.
        private static readonly int[] DX = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] DZ = { 0, 0, 1, -1, 1, -1, 1, -1 };

        private readonly Queue<NavCell> _frontier = new();
        private readonly HashSet<NavCell> _visited = new(NavCell.EqualityComparer);
        private readonly NavSampler.Sample[] _samples = new NavSampler.Sample[8];
        private readonly Stopwatch _clock = new();

        private NavGrid _grid;
        private NavigationSystem _system;
        private Bounds _bounds;
        private float _maxStep;

        public Status State { get; private set; } = Status.Idle;
        public int RaysCast { get; private set; }
        public int PointsAdded { get; private set; }

        /// <summary>
        /// Start a fill under <paramref name="from"/>.
        ///
        /// The first ray goes straight down from the player: the one place in the room that
        /// is certainly reachable is where they are standing. Everything else is discovered
        /// from there, which is what makes the fill bound itself to the room the player is
        /// actually in rather than the 60x60 m default floor slab.
        /// </summary>
        public bool Begin(NavigationSystem system, Vector3 from, Bounds bounds)
        {
            _system = system;
            _grid = system.Grid;
            _bounds = bounds;
            _maxStep = system.MaxStep;

            _frontier.Clear();
            _visited.Clear();
            RaysCast = 0;
            PointsAdded = 0;

            Physics.SyncTransforms();

            // ⚠ THE SEED IS THE ONE RAY THAT NEEDS A TALL COLUMN.
            //
            // Every other ray searches ±MaxStep around a height that is already known to
            // be ground. This one starts from the player's HEAD — about 1.6 m above the
            // floor — so the ordinary column would stop a metre short and the fill would
            // report "nothing walkable under the player" while they are plainly standing
            // on something.
            //
            // ⚠ AND THE TOP MUST START BELOW THE HEAD, NOT ABOVE IT.
            //
            // SamplerSettings centres the column on the height it is given, so a seed at
            // head height put ColumnTop ABOVE the head — and TopmostOnly then dutifully
            // selected the highest hit, which was the player's own head collider. The
            // fill seeded a point in mid-air above the player and produced two or three
            // points up there before running out of anywhere to go.
            //
            // The floor is always below the head, so the column starts just under it.
            // TopmostOnly is switched OFF here as well: the nearest-to-feet choice below
            // is the right selection for this one ray, and letting the sampler pre-filter
            // to the highest would throw away the floor in favour of a tabletop.
            var settings = system.SamplerSettings(from.y);
            settings.ColumnTop = from.y - system.SeedHeadClearance;
            settings.ColumnBottom = from.y - system.SeedDropDistance;
            settings.TopmostOnly = false;

            int n = NavSampler.SampleColumn(from.x, from.z, settings, _samples);
            RaysCast++;

            if (n == 0)
            {
                State = Status.Aborted;
                Debug.LogWarning("[NavFloodFill] nothing walkable under the player — " +
                                 "stand on the floor and try again.");
                return false;
            }

            // The HIGHEST sample below the head — which is the floor the player is
            // standing on, or the step they are standing on top of.
            //
            // Not "nearest to the head": that picks whatever is closest in absolute
            // distance, so standing at the bottom of a stairwell it would choose a
            // landing halfway up rather than the floor underfoot. The player stands on
            // the topmost surface beneath them, by definition.
            int best = 0;
            float bestY = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                if (_samples[i].Point.y <= bestY) continue;
                bestY = _samples[i].Point.y;
                best = i;
            }

            var seed = NavCell.FromWorld(_samples[best].Point, _grid.CellSize);

            _visited.Add(seed.Column);
            _grid.Set(seed, _samples[best].Point.y, 1f, NavPointFlags.Auto);
            _frontier.Enqueue(seed);
            PointsAdded++;

            State = Status.Running;
            return true;
        }

        /// <summary>
        /// Do a slice of work. Call once per frame while Running.
        ///
        /// A TIME budget rather than a ray count: ray cost varies about tenfold with room
        /// complexity, so a fixed count that is comfortable in an empty room drops frames
        /// in a full one. The ray ceiling is a second guard, not the primary one.
        /// </summary>
        public Status Step(float budgetMs, int rayCeiling)
        {
            if (State != Status.Running) return State;

            _clock.Restart();
            int raysThisFrame = 0;
            long budgetTicks = (long)(budgetMs * Stopwatch.Frequency / 1000f);

            while (_clock.ElapsedTicks < budgetTicks && raysThisFrame < rayCeiling)
            {
                if (_frontier.Count == 0)
                {
                    State = Status.Done;
                    return State;
                }

                var cell = _frontier.Dequeue();

                if (!_grid.TryGetSlot(cell, out int slot)) continue;
                float cellY = _grid.GetY(slot);

                var settings = _system.SamplerSettings(cellY);

                for (int i = 0; i < 8; i++)
                {
                    var neighbour = cell.Offset(DX[i], DZ[i]);

                    // THE termination rule: one ray per column, ever.
                    if (!_visited.Add(neighbour.Column)) continue;

                    float wx = (neighbour.X + 0.5f) * _grid.CellSize;
                    float wz = (neighbour.Z + 0.5f) * _grid.CellSize;

                    // Outside the authored volume. Without this a ramp leading onto the
                    // 60x60 m default floor slab floods the entire slab.
                    if (!_bounds.Contains(new Vector3(wx, cellY, wz))) continue;

                    int n = NavSampler.SampleColumn(wx, wz, settings, _samples);
                    RaysCast++;
                    raysThisFrame++;

                    for (int k = 0; k < n; k++)
                    {
                        // Not reachable from HERE, even though the ground exists — it will
                        // be found from whichever neighbour it is actually a step away from,
                        // or not at all, which is the correct answer for a ledge.
                        if (Mathf.Abs(_samples[k].Point.y - cellY) > _maxStep) continue;

                        var found = NavCell.FromWorld(_samples[k].Point, _grid.CellSize);

                        // This LAYER is already known. A brush-painted point lands here too,
                        // which is what makes the fill additive rather than destructive.
                        if (_grid.Contains(found)) continue;

                        if (!_grid.Set(found, _samples[k].Point.y, 1f, NavPointFlags.Auto))
                        {
                            State = Status.Aborted;
                            Debug.LogError($"[NavFloodFill] grid full at " +
                                           $"{NavGrid.MaxPoints} points after " +
                                           $"{RaysCast} rays. Raise the cell size or " +
                                           "shrink the bake volume.");
                            return State;
                        }

                        PointsAdded++;
                        _frontier.Enqueue(found);
                    }
                }
            }

            return State;
        }

        /// <summary>Stop where it is. The grid keeps everything found so far — a partial
        /// fill is useful, and throwing it away would punish the player for cancelling.</summary>
        public void Cancel()
        {
            if (State != Status.Running) return;

            State = Status.Aborted;
            _frontier.Clear();

            Debug.Log($"[NavFloodFill] cancelled after {RaysCast} rays, " +
                      $"{PointsAdded} points kept.");
        }

        public void Reset()
        {
            State = Status.Idle;
            _frontier.Clear();
            _visited.Clear();
        }
    }
}
