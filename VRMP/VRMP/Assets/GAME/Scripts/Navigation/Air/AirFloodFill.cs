// AirFloodFill.cs
// Grows the flying grid outward from the player, a slice of work per frame. NavFloodFill's
// design — budgeted, resumable, cancellable, additive, no InputGate hold — for the same
// reasons; read its header first.
//
// WHAT IS DIFFERENT:
//
//   A COLUMN IS SAMPLED ONCE BUT VISITED MANY TIMES. One column holds several gaps (under
//   the roof, over the roof), and each is reached from a different neighbour at a different
//   time. So the gaps are cached per column on first sampling, and every later visit picks
//   the cached gaps that overlap the gap it comes from. The ground fill could mark a column
//   "visited" and be done; here that would lose the roof the first time the room claimed
//   the column.
//
//   A NODE IS ONLY ADDED THROUGH A LINK. The ground fill adds whatever ground is within a
//   step. Air is everywhere, so "is there air next door" says nothing — the question is
//   whether a flyer can GET there from here, which is the link probe. That is also what
//   keeps the fill inside the room until it finds the window, then lets it out.
//
//   FOUR-WAY, not eight. Links are four-way; spreading eight-way would only discover
//   diagonal neighbours that then need a four-way link anyway.

using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace VRMP.Navigation
{
    public sealed class AirFloodFill
    {
        public enum Status
        {
            Idle,
            Running,
            Done,
            Aborted,
        }

        /// <summary>
        /// A link already probed: the -X/-Z end, the +X/+Z end, so both ends agree.
        ///
        /// ⚠ BOTH ENDS, not "the -X end and an axis". A gap beside a roofed column has two
        /// candidates next door (under the roof, over it); keyed by one end, whichever was
        /// probed first silently blocked the other — but only from one side, so the result
        /// depended on which way round the fill happened to reach the roof edge.
        /// </summary>
        private readonly struct LinkKey : System.IEquatable<LinkKey>
        {
            private readonly NavCell _low;
            private readonly NavCell _high;

            public LinkKey(NavCell low, NavCell high)
            {
                _low = low;
                _high = high;
            }

            public bool Equals(LinkKey o) => _low.Equals(o._low) && _high.Equals(o._high);
            public override bool Equals(object obj) => obj is LinkKey k && Equals(k);
            public override int GetHashCode() => _low.GetHashCode() * 31 + _high.GetHashCode();
        }

        private readonly Queue<NavCell> _frontier = new();
        private readonly HashSet<LinkKey> _probed = new();

        // Column -> range in _gapStore. Fill-time only; dropped on Reset.
        private readonly Dictionary<NavCell, Vector2Int> _columns = new(NavCell.EqualityComparer);
        private readonly List<AirSampler.Gap> _gapStore = new();
        private readonly AirSampler.Gap[] _scratch = new AirSampler.Gap[16];

        private readonly Stopwatch _clock = new();

        private AirGrid _grid;
        private AirSampler.Settings _settings;
        private Bounds _bounds;

        public Status State { get; private set; } = Status.Idle;
        public int QueriesCast { get; private set; }
        public int PointsAdded { get; private set; }

        /// <summary>
        /// Start a fill from the gap the player's head is in. The head, not the feet: the
        /// head is certainly in free air, and certainly inside a gap a flyer could share.
        /// </summary>
        public bool Begin(AirGrid grid, in AirSampler.Settings settings, Vector3 head, Bounds bounds)
        {
            _grid = grid;
            _settings = settings;
            _bounds = bounds;

            Reset();
            AirSampler.ResetQueryCount();

            Physics.SyncTransforms();

            int cx = Mathf.FloorToInt(head.x / grid.CellSize);
            int cz = Mathf.FloorToInt(head.z / grid.CellSize);

            var gaps = GapsOf(cx, cz);
            int seed = -1;
            for (int i = gaps.x; i < gaps.x + gaps.y; i++)
            {
                var g = _gapStore[i];
                if (head.y >= g.Floor && head.y <= g.Ceil) seed = i;
            }

            if (seed < 0)
            {
                State = Status.Aborted;
                Debug.LogWarning("[AirFloodFill] the player's head is not inside a gap of free " +
                                 "air tall enough for a flyer — try again away from low " +
                                 "ceilings or furniture.");
                return false;
            }

            var sg = _gapStore[seed];
            var key = grid.KeyFor(cx, cz, sg.Floor);

            if (!grid.Contains(key))
            {
                grid.Set(key, sg.Floor, sg.Ceil, 1f, Flags(sg, AirPointFlags.Auto));
                PointsAdded++;
            }

            _frontier.Enqueue(key);
            State = Status.Running;
            return true;
        }

        public Status Step(float budgetMs, int queryCeiling)
        {
            if (State != Status.Running) return State;

            _clock.Restart();
            long budgetTicks = (long)(budgetMs * Stopwatch.Frequency / 1000f);
            int startQueries = AirSampler.QueryCount;

            while (_clock.ElapsedTicks < budgetTicks &&
                   AirSampler.QueryCount - startQueries < queryCeiling)
            {
                if (_frontier.Count == 0)
                {
                    State = Status.Done;
                    break;
                }

                var cell = _frontier.Dequeue();
                if (!_grid.TryGetSlot(cell, out int slot)) continue;

                float floorA = _grid.GetFloor(slot);
                float ceilA = _grid.GetCeil(slot);
                float ax = (cell.X + 0.5f) * _grid.CellSize;
                float az = (cell.Z + 0.5f) * _grid.CellSize;

                for (int d = 0; d < 4; d++)
                {
                    int nx = cell.X + AirGrid.DirX[d];
                    int nz = cell.Z + AirGrid.DirZ[d];

                    float wx = (nx + 0.5f) * _grid.CellSize;
                    float wz = (nz + 0.5f) * _grid.CellSize;
                    if (wx < _bounds.min.x || wx > _bounds.max.x ||
                        wz < _bounds.min.z || wz > _bounds.max.z) continue;

                    var gaps = GapsOf(nx, nz);

                    for (int i = gaps.x; i < gaps.x + gaps.y; i++)
                    {
                        var g = _gapStore[i];
                        if (Mathf.Min(ceilA, g.Ceil) - Mathf.Max(floorA, g.Floor) < _settings.AgentSize)
                            continue;

                        var nkey = _grid.KeyFor(nx, nz, g.Floor);

                        // A painted node keeps ITS gap — the fill is additive.
                        float nFloor = g.Floor, nCeil = g.Ceil;
                        bool exists = _grid.TryGetSlot(nkey, out int nslot);
                        if (exists)
                        {
                            nFloor = _grid.GetFloor(nslot);
                            nCeil = _grid.GetCeil(nslot);
                        }

                        bool forward = d == AirGrid.PosX || d == AirGrid.PosZ;
                        if (!_probed.Add(forward ? new LinkKey(cell, nkey) : new LinkKey(nkey, cell))) continue;

                        if (!AirSampler.ProbeLink(ax, az, AirGrid.DirX[d], AirGrid.DirZ[d],
                                                  floorA, ceilA, nFloor, nCeil, _settings,
                                                  out float lo, out float hi))
                        {
                            AirNavDiagnostics.ReportBlocked(new Vector3(ax, floorA, az),
                                                            AirSampler.LastBlocker);
                            continue;
                        }

                        if (!exists)
                        {
                            if (!_grid.Set(nkey, nFloor, nCeil, 1f, Flags(g, AirPointFlags.Auto)))
                            {
                                State = Status.Aborted;
                                Debug.LogError($"[AirFloodFill] grid full at {AirGrid.MaxPoints} " +
                                               "nodes. Raise the cell size or shrink the volume.");
                                return State;
                            }
                        }

                        // Every gap next door that probes clear gets its own link — under a
                        // bridge AND over it. A write can still fail (the far node missing,
                        // which a fresh Set rules out), and a node reached only through a
                        // failed link was not reached: keeping it would grow an island.
                        if (!_grid.SetLink(slot, d, lo, hi))
                        {
                            if (!exists) _grid.Remove(nkey);
                            continue;
                        }

                        if (!exists)
                        {
                            PointsAdded++;
                            _frontier.Enqueue(nkey);
                        }
                    }
                }
            }

            QueriesCast = AirSampler.QueryCount;
            return State;
        }

        /// <summary>Gaps of a column, sampled once and cached. Returned as (start, count)
        /// into _gapStore.</summary>
        private Vector2Int GapsOf(int x, int z)
        {
            var col = new NavCell(x, 0, z);
            if (_columns.TryGetValue(col, out var range)) return range;

            int n = AirSampler.SampleColumn((x + 0.5f) * _grid.CellSize, (z + 0.5f) * _grid.CellSize,
                                            _settings, _scratch);

            range = new Vector2Int(_gapStore.Count, n);
            for (int i = 0; i < n; i++) _gapStore.Add(_scratch[i]);

            _columns[col] = range;
            return range;
        }

        private static AirPointFlags Flags(in AirSampler.Gap g, AirPointFlags origin) =>
            g.OpenSky ? origin | AirPointFlags.OpenSky : origin;

        public void Cancel()
        {
            if (State != Status.Running) return;

            State = Status.Aborted;
            _frontier.Clear();

            Debug.Log($"[AirFloodFill] cancelled after {AirSampler.QueryCount} queries, " +
                      $"{PointsAdded} nodes kept.");
        }

        public void Reset()
        {
            State = Status.Idle;
            _frontier.Clear();
            _probed.Clear();
            _columns.Clear();
            _gapStore.Clear();
            PointsAdded = 0;
            QueriesCast = 0;
        }
    }
}
