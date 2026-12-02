// NavPathWorker.cs
// One background thread that owns the navigation runners' pathfinding.
//
// ⚠ WHY A THREAD. Every main-thread version of this cost frames — see NavGraphSnapshot's
// header for the numbers. Spreading A* across frames on the main thread still charges the
// frame for each slice; a worker charges it nothing. The main thread's whole share is:
//   - once per settled grid edit: copy four arrays (NavGrid.Snapshot) and post them;
//   - per request: enqueue a few floats;
//   - per frame: drain finished results.
// Building the graph (index, adjacency, island labels) and every search happen here.
//
// THREAD RULES — load-bearing, because a violation is a crash on device, not an exception:
//   - no Unity API on the worker except plain managed maths (Vector3, Mathf.Abs/Sqrt/...).
//     No Debug.Log, no Time, no UnityEngine.Random: errors are queued and logged by the
//     main thread, randomness is System.Random;
//   - the worker never touches NavGrid, only snapshots it built from copies;
//   - a snapshot is immutable once published, so the main thread may read Graph's version
//     without a lock.
//
// STALE WORK IS DROPPED, NOT CANCELLED. A request carries the grid version it was made for;
// a result for an older version is still returned (cheap) and the caller ignores it. Only the
// newest pending snapshot is ever built — a burst of edits builds once.
//
// PIVOT SPACE in and out — see NavSpace.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace VRMP.Navigation
{
    public sealed class NavPathWorker : System.IDisposable
    {
        public struct Request
        {
            public int Runner;
            public int Ticket;
            public int Version;

            public Vector3 From;          // pivot space
            public bool HasTarget;        // run to Target; otherwise wander
            public Vector3 Target;        // pivot space

            public float WanderMin, WanderMax;
            public int SnapRadiusCells;
            public float SnapHeight;
        }

        public sealed class Result
        {
            public int Runner, Ticket, Version;
            public bool Ok;

            /// <summary>The target was on another island (or off the grid), so this is a
            /// wander leg on the runner's own island instead.</summary>
            public bool Detour;

            public readonly List<Vector3> Points = new();   // pivot space
            public int Expanded;
        }

        private sealed class SnapshotJob
        {
            public int Version;
            public float CellSize, MaxStep;
            public NavCell[] Cells;
            public float[] Y, Cost;
            public NavPointFlags[] Flags;
        }

        private readonly ConcurrentQueue<Request> _requests = new();
        private readonly ConcurrentQueue<Result> _results = new();
        private readonly ConcurrentBag<Result> _pool = new();
        private readonly ConcurrentQueue<string> _errors = new();
        private readonly AutoResetEvent _signal = new(false);

        private SnapshotJob _pendingSnapshot;           // newest wins; swapped atomically
        private volatile NavGraphSnapshot _graph;
        private volatile bool _stop;
        private Thread _thread;

        /// <summary>The graph searches currently run on, or null before the first build.</summary>
        public NavGraphSnapshot Graph => _graph;

        /// <summary>True when the graph for exactly this grid version is ready.</summary>
        public bool IsReadyFor(int version)
        {
            var g = _graph;
            return g != null && g.Version == version;
        }

        // --- Main thread -------------------------------------------------------------------

        /// <summary>Copy the grid and have the worker build a graph for it. Main thread.</summary>
        public void PostSnapshot(NavGrid grid, float maxStep)
        {
            grid.Snapshot(out var cells, out var y, out var cost, out var flags);

            Interlocked.Exchange(ref _pendingSnapshot, new SnapshotJob
            {
                Version = grid.Version,
                CellSize = grid.CellSize,
                MaxStep = maxStep,
                Cells = cells,
                Y = y,
                Cost = cost,
                Flags = flags,
            });

            EnsureThread();
            _signal.Set();
        }

        public void PostRequest(in Request r)
        {
            _requests.Enqueue(r);
            EnsureThread();
            _signal.Set();
        }

        public bool TryTakeResult(out Result r) => _results.TryDequeue(out r);

        /// <summary>Hand a consumed result back for reuse.</summary>
        public void Recycle(Result r)
        {
            if (r == null) return;
            r.Points.Clear();
            _pool.Add(r);
        }

        /// <summary>Errors the worker caught since the last call (logged by the caller —
        /// the worker must not call Debug.Log).</summary>
        public bool TryTakeError(out string error) => _errors.TryDequeue(out error);

        private void EnsureThread()
        {
            if (_thread != null) return;

            _thread = new Thread(Run)
            {
                Name = "VRMP NavPathWorker",
                IsBackground = true,                  // never keeps the app alive on quit
                Priority = System.Threading.ThreadPriority.BelowNormal,
            };
            _thread.Start();
        }

        public void Dispose()
        {
            _stop = true;
            _signal.Set();
            if (_thread != null && !_thread.Join(200))
                _errors.Enqueue("NavPathWorker: thread did not stop within 200 ms.");
            _thread = null;
        }

        // --- Worker ------------------------------------------------------------------------

        private void Run()
        {
            var search = new NavGraphSnapshot.Search();
            var rng = new System.Random();

            while (!_stop)
            {
                _signal.WaitOne(250);
                if (_stop) break;

                try
                {
                    // Newest snapshot first, so requests made for it find it built.
                    var job = Interlocked.Exchange(ref _pendingSnapshot, null);
                    if (job != null)
                        _graph = new NavGraphSnapshot(job.Version, job.CellSize, job.MaxStep,
                                                      job.Cells, job.Y, job.Cost, job.Flags);

                    while (!_stop && _requests.TryDequeue(out var req))
                    {
                        // A newer snapshot arrived mid-queue: build it before serving more.
                        var newer = Interlocked.Exchange(ref _pendingSnapshot, null);
                        if (newer != null)
                            _graph = new NavGraphSnapshot(newer.Version, newer.CellSize, newer.MaxStep,
                                                          newer.Cells, newer.Y, newer.Cost, newer.Flags);

                        _results.Enqueue(Serve(req, _graph, search, rng));
                    }
                }
                catch (System.Exception e)
                {
                    _errors.Enqueue("NavPathWorker: " + e);
                }
            }
        }

        private Result Serve(in Request req, NavGraphSnapshot g, NavGraphSnapshot.Search search,
                             System.Random rng)
        {
            if (!_pool.TryTake(out var r)) r = new Result();
            r.Points.Clear();
            r.Runner = req.Runner;
            r.Ticket = req.Ticket;
            r.Version = req.Version;
            r.Ok = false;
            r.Detour = false;
            r.Expanded = 0;

            // Made for another grid: let the caller drop it and ask again.
            if (g == null || g.Version != req.Version) return r;

            if (!g.TryFindNearest(req.From, req.SnapRadiusCells, req.SnapHeight, out int start))
                return r;

            int island = g.IslandOf(start);
            int goal = -1;

            // ⚠ THE ISLAND CHECK COMES FIRST. A goal on another island is the one search that
            // can only fail, and it is also the most expensive one — see NavGraphSnapshot.
            if (req.HasTarget &&
                g.TryFindNearest(req.Target, req.SnapRadiusCells, req.SnapHeight, out int t) &&
                g.IslandOf(t) == island)
                goal = t;

            if (goal < 0)
            {
                r.Detour = req.HasTarget;
                goal = g.RandomSlotOnIsland(island, req.From, req.WanderMin, req.WanderMax, rng);
                if (goal < 0) return r;
            }

            r.Ok = search.Find(g, start, goal, r.Points) && r.Points.Count > 0;
            r.Expanded = search.LastExpanded;
            return r;
        }
    }
}
