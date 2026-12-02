// NavGraphSnapshot.cs
// An immutable copy of the ground grid, built and searched OFF the main thread.
//
// ⚠ WHY. A* on the live grid ran on the main thread and could not be made cheap enough:
// measured in the Editor on a 40 000-point room, a search that can only fail cost 147 ms, a
// successful one across the room 48 ms, and even the island labels that avoid the failing
// case cost ~6 ms a frame while they were built. The navigation runners asked for these
// several times a second. NavPathWorker now runs all of it on a background thread over this
// snapshot; the main thread only copies four arrays once per settled edit.
//
// IMMUTABLE ONCE BUILT. The worker is the only thread that touches a snapshot while it is
// being built, and nothing writes to it afterwards, so searches need no locks. A grid edit
// produces a NEW snapshot; the old one is dropped when nothing references it.
//
// THE SAME RULES AS NavGrid AND NavPath, PORTED, NOT RE-INVENTED:
//   - neighbours: four directions, far point by NEAREST HEIGHT within MaxStep, both passable
//     (NavGrid.GetNeighbours);
//   - snapping: expanding square rings, passable only, ties by 3D distance
//     (NavGrid.TryFindNearest);
//   - cost: distance including the climb times the cost of the point ENTERED, heuristic
//     scaled by the cheapest cost so it stays admissible (NavPath);
//   - string pulling forward, never across a cost change (NavPath.Smooth).
// What changes is the representation: slots and CSR adjacency in int arrays, so the search
// loop does no dictionary lookups at all.
//
// PIVOT SPACE throughout, like the grid — see NavSpace. Callers convert.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Navigation
{
    public sealed class NavGraphSnapshot
    {
        public readonly int Version;
        public readonly float CellSize;
        public readonly float MaxStep;
        public int Count => _y.Length;
        public int IslandCount { get; private set; }

        private readonly NavCell[] _cells;
        private readonly float[] _y;
        private readonly float[] _cost;
        private readonly bool[] _passable;
        private readonly Dictionary<NavCell, int> _index;

        // CSR adjacency: neighbours of slot s are _adj[_adjStart[s] .. _adjStart[s + 1]).
        private readonly int[] _adjStart;
        private readonly int[] _adj;

        private readonly int[] _island;
        private readonly float _minCost;

        /// <summary>Build from copies taken on the main thread (NavGrid.Snapshot). Runs on
        /// the worker; the arrays become this snapshot's own.</summary>
        public NavGraphSnapshot(int version, float cellSize, float maxStep,
                                NavCell[] cells, float[] y, float[] cost, NavPointFlags[] flags)
        {
            Version = version;
            CellSize = Mathf.Max(0.01f, cellSize);
            MaxStep = maxStep;

            _cells = cells;
            _y = y;
            _cost = cost;

            int n = y.Length;
            _passable = new bool[n];
            _index = new Dictionary<NavCell, int>(n, NavCell.EqualityComparer);

            float min = 1f;
            for (int i = 0; i < n; i++)
            {
                _passable[i] = (flags[i] & NavPointFlags.Passable) != 0;
                _index[cells[i]] = i;
                if (cost[i] > 0f && cost[i] < min) min = cost[i];
            }
            _minCost = Mathf.Max(min, 0.01f);

            // Adjacency, in two passes so it fits one exact array.
            _adjStart = new int[n + 1];
            var scratch = new int[4];
            int total = 0;
            for (int s = 0; s < n; s++)
            {
                _adjStart[s] = total;
                total += Neighbours(s, scratch);
            }
            _adjStart[n] = total;

            _adj = new int[total];
            for (int s = 0; s < n; s++)
            {
                int k = Neighbours(s, scratch);
                System.Array.Copy(scratch, 0, _adj, _adjStart[s], k);
            }

            _island = new int[n];
            LabelIslands();
        }

        // --- Grid queries (ports of NavGrid) ------------------------------------------------

        private static readonly int[] DX = { 1, -1, 0, 0 };
        private static readonly int[] DZ = { 0, 0, 1, -1 };

        private int Neighbours(int slot, int[] into)
        {
            if (!_passable[slot]) return 0;

            var c = _cells[slot];
            float y = _y[slot];
            int written = 0;

            for (int i = 0; i < 4; i++)
            {
                if (!TryFindNearestLayer(c.X + DX[i], c.Z + DZ[i], y, MaxStep, out int far)) continue;
                if (Mathf.Abs(_y[far] - y) > MaxStep) continue;
                if (!_passable[far]) continue;
                into[written++] = far;
            }

            return written;
        }

        /// <summary>The slot in column (x, z) nearest to height y within tolerance.</summary>
        public bool TryFindNearestLayer(int x, int z, float y, float tolerance, out int found)
        {
            found = -1;
            int centre = Mathf.FloorToInt(y / CellSize);
            int span = Mathf.Max(1, Mathf.CeilToInt(tolerance / CellSize) + 1);
            float best = float.MaxValue;

            for (int dy = -span; dy <= span; dy++)
            {
                if (!_index.TryGetValue(new NavCell(x, centre + dy, z), out int slot)) continue;
                float d = Mathf.Abs(_y[slot] - y);
                if (d > tolerance || d >= best) continue;
                best = d;
                found = slot;
            }

            return found >= 0;
        }

        /// <summary>The passable point nearest a position (pivot space), by expanding rings.</summary>
        public bool TryFindNearest(Vector3 p, int maxRadiusCells, float heightTolerance, out int found)
        {
            found = -1;
            int cx = Mathf.FloorToInt(p.x / CellSize);
            int cz = Mathf.FloorToInt(p.z / CellSize);

            for (int r = 0; r <= maxRadiusCells; r++)
            {
                float best = float.MaxValue;

                for (int dx = -r; dx <= r; dx++)
                for (int dz = -r; dz <= r; dz++)
                {
                    if (r > 0 && Mathf.Abs(dx) != r && Mathf.Abs(dz) != r) continue;
                    if (!TryFindNearestLayer(cx + dx, cz + dz, p.y, heightTolerance, out int s)) continue;
                    if (!_passable[s]) continue;

                    var w = PointOf(s);
                    float d = (w - p).sqrMagnitude;
                    if (d >= best) continue;
                    best = d;
                    found = s;
                }

                if (found >= 0) return true;
            }

            return false;
        }

        public Vector3 PointOf(int slot)
        {
            var c = _cells[slot];
            return new Vector3((c.X + 0.5f) * CellSize, _y[slot], (c.Z + 0.5f) * CellSize);
        }

        public int IslandOf(int slot) => slot >= 0 && slot < _island.Length ? _island[slot] : -1;

        // --- Islands ---------------------------------------------------------------------

        // Every island's slots, contiguous: island k is _islandSlots[_islandStart[k] ..
        // _islandStart[k + 1]). The BFS that labels the islands writes this list as it goes.
        private int[] _islandSlots = System.Array.Empty<int>();
        private int[] _islandStart = { 0 };

        /// <summary>Connected islands over the same adjacency A* walks. Comparing two labels
        /// is how a search that can only fail is never started.</summary>
        private void LabelIslands()
        {
            int n = _island.Length;
            for (int i = 0; i < n; i++) _island[i] = -1;

            // One running queue across all islands, never reset: what it holds at the end IS
            // every island's slot list, in label order.
            var queue = new int[n];
            var starts = new List<int> { 0 };
            int head = 0, tail = 0, label = 0;

            for (int seed = 0; seed < n; seed++)
            {
                if (!_passable[seed] || _island[seed] >= 0) continue;

                _island[seed] = label;
                queue[tail++] = seed;

                while (head < tail)
                {
                    int s = queue[head++];
                    for (int a = _adjStart[s]; a < _adjStart[s + 1]; a++)
                    {
                        int f = _adj[a];
                        if (_island[f] >= 0) continue;
                        _island[f] = label;
                        queue[tail++] = f;
                    }
                }

                starts.Add(tail);
                label++;
            }

            _islandSlots = queue;
            _islandStart = starts.ToArray();
            IslandCount = label;
        }

        /// <summary>How many points an island has.</summary>
        public int IslandSize(int island) =>
            island >= 0 && island < IslandCount ? _islandStart[island + 1] - _islandStart[island] : 0;

        /// <summary>
        /// A random slot ON the island, preferring one min..max metres away.
        ///
        /// ⚠ DRAWN FROM THE ISLAND'S OWN LIST, NOT FROM THE WHOLE GRID. Sampling the whole grid
        /// and keeping hits on the island missed small islands almost every time — a second
        /// storey of a few hundred points in a 40 000-point grid is ~1 %, so 32 draws usually
        /// found nothing, the detour failed, and the runner stood at its spawn retrying forever.
        /// </summary>
        public int RandomSlotOnIsland(int island, Vector3 from, float minDist, float maxDist,
                                      System.Random rng, int attempts = 32)
        {
            int size = IslandSize(island);
            if (size == 0) return -1;

            int first = _islandStart[island];
            float min2 = minDist * minDist, max2 = maxDist * maxDist;
            int fallback = -1;
            float fallbackD2 = -1f;

            for (int i = 0; i < attempts; i++)
            {
                int s = _islandSlots[first + rng.Next(size)];

                var p = PointOf(s);
                float dx = p.x - from.x, dz = p.z - from.z;
                float d2 = dx * dx + dz * dz;
                if (d2 >= min2 && d2 <= max2) return s;

                // Nothing in the band (an island smaller than the band): the FARTHEST draw,
                // so the runner still runs somewhere rather than to its own feet.
                if (d2 > fallbackD2)
                {
                    fallbackD2 = d2;
                    fallback = s;
                }
            }

            return fallback;
        }

        // --- A* (port of NavPath, on slots) -------------------------------------------------

        /// <summary>Per-thread search state. One per worker; never shared.</summary>
        public sealed class Search
        {
            private const float Scale = 1000f;

            private int[] _g = System.Array.Empty<int>();
            private int[] _from = System.Array.Empty<int>();
            private int[] _closedStamp = System.Array.Empty<int>();
            private int[] _seenStamp = System.Array.Empty<int>();
            private int _stamp;

            private readonly List<(int slot, int f, int h)> _open = new();
            private readonly List<int> _reverse = new();

            public int LastExpanded { get; private set; }

            private void Ensure(int n)
            {
                if (_g.Length >= n) return;

                // Not Mathf.NextPowerOfTwo: that one is a native call, and this runs on a
                // worker thread. Everything else used here is plain managed maths.
                int size = 256;
                while (size < n) size <<= 1;
                _g = new int[size];
                _from = new int[size];
                _closedStamp = new int[size];
                _seenStamp = new int[size];
                _stamp = 0;
            }

            /// <summary>
            /// Path from slot to slot, smoothed, into <paramref name="into"/> (pivot space).
            /// Callers check islands first; a different island here returns false at once.
            /// </summary>
            public bool Find(NavGraphSnapshot g, int start, int goal, List<Vector3> into,
                             float costTolerance = 0.01f)
            {
                into.Clear();
                LastExpanded = 0;
                if (start < 0 || goal < 0) return false;
                if (g._island[start] != g._island[goal] || g._island[start] < 0) return false;

                if (start == goal)
                {
                    into.Add(g.PointOf(goal));
                    return true;
                }

                Ensure(g.Count);
                if (++_stamp == int.MaxValue)
                {
                    System.Array.Clear(_closedStamp, 0, _closedStamp.Length);
                    System.Array.Clear(_seenStamp, 0, _seenStamp.Length);
                    _stamp = 1;
                }

                _open.Clear();
                _g[start] = 0;
                _from[start] = -1;
                _seenStamp[start] = _stamp;
                Push(start, Heuristic(g, start, goal), Heuristic(g, start, goal));

                while (_open.Count > 0)
                {
                    int current = Pop();
                    if (_closedStamp[current] == _stamp) continue;
                    _closedStamp[current] = _stamp;
                    LastExpanded++;

                    if (current == goal) return Reconstruct(g, start, goal, costTolerance, into);

                    float cy = g._y[current];
                    var cc = g._cells[current];
                    int cg = _g[current];

                    for (int a = g._adjStart[current]; a < g._adjStart[current + 1]; a++)
                    {
                        int next = g._adj[a];
                        if (_closedStamp[next] == _stamp) continue;

                        var nc = g._cells[next];
                        float dx = (nc.X - cc.X) * g.CellSize;
                        float dz = (nc.Z - cc.Z) * g.CellSize;
                        float dy = g._y[next] - cy;
                        float dist = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);

                        int tentative = cg + Mathf.Max(1, Mathf.RoundToInt(dist * g._cost[next] * Scale));
                        if (_seenStamp[next] == _stamp && tentative >= _g[next]) continue;

                        _seenStamp[next] = _stamp;
                        _g[next] = tentative;
                        _from[next] = current;

                        int h = Heuristic(g, next, goal);
                        Push(next, tentative + h, h);
                    }
                }

                return false;
            }

            private static int Heuristic(NavGraphSnapshot g, int a, int b)
            {
                var ca = g._cells[a];
                var cb = g._cells[b];
                float dx = (cb.X - ca.X) * g.CellSize;
                float dz = (cb.Z - ca.Z) * g.CellSize;
                float dy = g._y[b] - g._y[a];
                return Mathf.RoundToInt(Mathf.Sqrt(dx * dx + dy * dy + dz * dz) * g._minCost * Scale);
            }

            private bool Reconstruct(NavGraphSnapshot g, int start, int goal, float costTolerance,
                                     List<Vector3> into)
            {
                _reverse.Clear();
                int guard = g.Count + 2;
                for (int s = goal; s >= 0; s = _from[s])
                {
                    _reverse.Add(s);
                    if (s == start) break;
                    if (--guard < 0) return false;
                }
                _reverse.Reverse();

                // String pulling, forward — NavPath.Smooth explains why forward.
                into.Add(g.PointOf(_reverse[0]));
                int at = 0;
                while (at < _reverse.Count - 1)
                {
                    int j = at + 1;
                    while (j + 1 <= _reverse.Count - 1 &&
                           LineIsClear(g, _reverse[at], _reverse[j + 1], costTolerance))
                        j++;

                    into.Add(g.PointOf(_reverse[j]));
                    at = j;
                }

                return into.Count > 0;
            }

            private static bool LineIsClear(NavGraphSnapshot g, int a, int b, float costTolerance)
            {
                var ca = g._cells[a];
                var cb = g._cells[b];
                int dx = cb.X - ca.X, dz = cb.Z - ca.Z;
                int n = Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz));
                if (n <= 1) return true;   // NavPath: adjacent cells are always clear

                float baseCost = g._cost[a];
                float prevY = g._y[a];

                for (int i = 1; i <= n; i++)
                {
                    float t = (float)i / n;
                    int x = ca.X + Mathf.RoundToInt(dx * t);
                    int z = ca.Z + Mathf.RoundToInt(dz * t);

                    if (!g.TryFindNearestLayer(x, z, prevY, g.MaxStep, out int s)) return false;
                    if (!g._passable[s]) return false;
                    if (Mathf.Abs(g._cost[s] - baseCost) > costTolerance) return false;
                    if (Mathf.Abs(g._y[s] - prevY) > g.MaxStep) return false;
                    prevY = g._y[s];
                }

                return true;
            }

            private void Push(int slot, int f, int h)
            {
                _open.Add((slot, f, h));
                int i = _open.Count - 1;
                while (i > 0)
                {
                    int parent = (i - 1) / 2;
                    if (!Less(i, parent)) break;
                    (_open[parent], _open[i]) = (_open[i], _open[parent]);
                    i = parent;
                }
            }

            private bool Less(int a, int b)
            {
                if (_open[a].f != _open[b].f) return _open[a].f < _open[b].f;
                return _open[a].h < _open[b].h;
            }

            private int Pop()
            {
                var top = _open[0];
                int last = _open.Count - 1;
                _open[0] = _open[last];
                _open.RemoveAt(last);

                int i = 0;
                while (true)
                {
                    int l = i * 2 + 1, r = l + 1, small = i;
                    if (l < _open.Count && Less(l, small)) small = l;
                    if (r < _open.Count && Less(r, small)) small = r;
                    if (small == i) break;
                    (_open[small], _open[i]) = (_open[i], _open[small]);
                    i = small;
                }

                return top.slot;
            }
        }
    }
}
