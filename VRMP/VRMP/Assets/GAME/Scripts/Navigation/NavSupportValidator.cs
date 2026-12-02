// NavSupportValidator.cs
// Removes navigation points whose supporting surface is gone — the table they were painted
// on was deleted while the player was out of navigation mode.
//
// WHY IT EXISTS
// Points outlive their surface. Paint navigation on a table, leave the mode, delete the
// table, come back: the points hang in the air where the table top was, and the only ways
// to get rid of them were the eraser (NavigationController.TryAimAtGrid exists precisely
// so the eraser can still reach them) or "clear everything". Nothing re-checked the grid
// against the room.
//
// WHAT IT DOES
// On every entry into navigation mode (NavigationController), it walks EVERY point of
// both grids — a slice per frame, like the flood fill — and re-asks the room whether
// there is still something under it. Points with nothing under them turn red as the scan
// reaches them, hold for a moment, fade out together, and are removed in one go with a
// puff of particles, so the player can see they went BECAUSE the thing under them went.
//
// ⚠ SUPPORT ONLY, NOT FULL WALKABILITY.
// A point is kept as long as there is a surface under it. Headroom and wall clearance are
// NOT re-judged: a block placed on top of a point is not "the object under it was
// deleted", and pruning those would delete navigation the player never asked to lose.
//
// ⚠ HIDDEN OBJECTS COUNT AS SUPPORT.
// Hiding (A in Main) disables the colliders exactly like deletion does, so to a raycast a
// hidden table and a deleted table are identical. Hiding is temporary — the object is
// still in the room — so a point over a hidden object is kept. Hidden objects are found
// through HiddenObjects.Roots() and their RENDERER bounds, which stay valid while
// forceRenderingOff is set (the colliders, being disabled, report nothing).
//
// ⚠ THE REMOVAL IS ONE UNDO STEP, AND THAT IS ALSO HOW IT GETS SAVED.
// Autosave only notices a change through UndoManager.Revision (SaveSession.Dirty). A prune
// that skipped UndoManager.Record would be visible now and silently back after a reload.
// Recording it also means Undo brings the points back, which is the right answer if the
// player undoes the deletion of the table afterwards.
//
// MOVED OBJECTS
// Moving a block is, for the points that stood on it, the same as deleting it from under
// them: at the OLD place there is nothing left, so those points go red and are removed
// like any other. Nothing is created at the new place — by the player's decision the
// check only cleans up; navigation on the new place is painted.
//
// What does need care is a block moved only a little UP or DOWN. Support is searched
// within a step of the point, so the surface is still "found" — and without more, the
// points would stay at the old height, floating over the table or sunk into it. So a
// point whose surface is found more than a centimetre off is RE-SEATED onto it, quietly
// (no red: it is not going anywhere), in the same commit and undo step as the removals.
// For air nodes the gap's floor or ceiling moved, which also invalidates their links, so
// a re-seated node is re-linked with the brush's own probe (AirLinker).
//
// ⚠ NOTHING IS REMOVED UNLESS THE FADE FINISHES. Leaving the mode (or cancelling from the
// panel) mid-check clears the red marks and removes nothing; the next entry checks again.
// Points never vanish without the player having watched them go.

using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using VRMP.Build.Fx;
using VRMP.Build.Hide;
using VRMP.Core;
using VRMP.Core.Undo;
using Debug = UnityEngine.Debug;

namespace VRMP.Navigation
{
    public sealed class NavSupportValidator
    {
        public enum Phase
        {
            Idle,
            Scanning,   // walking the grids, marking unsupported points red
            Holding,    // all found; red held for a moment so it can be seen
            Fading,     // red fades out, then everything marked is removed
        }

        // Frame budget for the scan. The same figure the flood fill uses: the game stays at
        // full rate, and a 40 000-point room is checked in a couple of seconds.
        private const float BudgetMs = 2f;

        private const float HoldSeconds = 0.35f;
        private const float FadeSeconds = 0.5f;

        private static readonly int DoomFadeId = Shader.PropertyToID("_VRMPNavDoomFade");

        public Phase State { get; private set; } = Phase.Idle;
        public bool IsBusy => State != Phase.Idle;

        /// <summary>Points looked at so far, out of <see cref="Total"/>. For the status line.</summary>
        public int Checked { get; private set; }
        public int Total { get; private set; }

        /// <summary>Points found with nothing under them so far.</summary>
        public int DoomedCount => _groundDoomed.Count + _airDoomed.Count;

        /// <summary>Points whose surface moved up or down a little, to be re-seated.</summary>
        public int ReseatCount => _groundSeat.Count + _airSeat.Count;

        // Below this (grid-local metres) a height difference is the noise of the pivot <->
        // world round trip, not a moved surface.
        private const float ReseatEpsilon = 0.01f;

        private NavigationSystem _ground;
        private AirNavigationSystem _air;
        private NavGrid _groundGrid;
        private AirGrid _airGrid;

        private readonly Queue<NavCell> _groundQueue = new();
        private readonly Queue<Vector2Int> _airColumns = new();

        private readonly List<NavCell> _groundDoomed = new();
        private readonly List<NavCell> _airDoomed = new();

        // Re-seats: the point, and where its surface is now.
        private readonly List<NavCell> _groundSeat = new();
        private readonly List<float> _groundSeatY = new();
        private readonly List<NavCell> _airSeat = new();
        private readonly List<AirSampler.Gap> _airSeatGap = new();

        // The undo record, built at commit. Every cell is captured the FIRST time it is
        // touched — before anything changes it — with the transient Doomed bit masked off,
        // so Undo restores the state from before the check ever ran.
        private readonly Dictionary<NavCell, int> _gIndex = new(NavCell.EqualityComparer);
        private readonly List<NavCell> _gCells = new();
        private readonly List<float> _gY = new();
        private readonly List<float> _gCost = new();
        private readonly List<NavPointFlags> _gFlags = new();

        private readonly Dictionary<NavCell, int> _aIndex = new(NavCell.EqualityComparer);
        private readonly List<NavCell> _aCells = new();
        private readonly List<AirNodeState> _aBefore = new();
        private System.Action<AirGrid, NavCell> _airTouchCb;

        private readonly List<Bounds> _hidden = new();

        private readonly RaycastHit[] _hits = new RaycastHit[32];
        private readonly AirSampler.Gap[] _gaps = new AirSampler.Gap[32];
        private readonly HashSet<NavCell> _dirty = new(NavCell.EqualityComparer);
        private readonly HashSet<int> _airDirty = new();
        private readonly List<Vector3> _burst = new();
        private readonly Stopwatch _clock = new();

        private float _phaseStart;
        private float _scanStart;

        /// <summary>
        /// Start checking both grids. Does nothing when there is nothing to check, or when a
        /// grid is being filled (a fill is writing points; checking them half-written would
        /// be checking the wrong thing).
        /// </summary>
        public void Begin(NavigationSystem ground, AirNavigationSystem air)
        {
            Cancel();

            bool doGround = ground != null && ground.Grid != null &&
                            !ground.IsFilling && ground.Grid.Count > 0;
            bool doAir = air != null && air.Grid != null &&
                         !air.IsFilling && air.Grid.Count > 0;

            if (!doGround && !doAir) return;

            // AutoSyncTransforms is off project-wide: a block deleted or moved since the last
            // physics step is not what the raycasts would see without this.
            Physics.SyncTransforms();

            _ground = doGround ? ground : null;
            _groundGrid = doGround ? ground.Grid : null;
            _air = doAir ? air : null;
            _airGrid = doAir ? air.Grid : null;

            Total = 0;
            Checked = 0;

            // CELLS, not slots: removals swap-with-last and would shuffle a slot list. Each
            // cell is re-resolved with TryGetSlot when its turn comes, as the fill does.
            if (doGround)
            {
                for (int i = 0; i < _groundGrid.Count; i++)
                    _groundQueue.Enqueue(_groundGrid.GetCell(i));
                Total += _groundGrid.Count;
            }

            // Air is checked per COLUMN: one sample returns every gap in it, and all the
            // nodes stacked in that column are matched against the same answer.
            if (doAir)
            {
                var seen = new HashSet<Vector2Int>();
                for (int i = 0; i < _airGrid.Count; i++)
                {
                    var c = _airGrid.GetCell(i);
                    var col = new Vector2Int(c.X, c.Z);
                    if (seen.Add(col)) _airColumns.Enqueue(col);
                }
                Total += _airGrid.Count;
            }

            CollectHiddenBounds(doGround ? ground.MaxStep : 0.2f);

            Shader.SetGlobalFloat(DoomFadeId, 1f);
            _scanStart = Time.unscaledTime;
            State = Phase.Scanning;
        }

        /// <summary>Advance by one frame. Call every frame while navigation mode is open.</summary>
        public void Tick()
        {
            if (State == Phase.Idle) return;

            // A grid replaced underneath (load, cell-size change) invalidates everything
            // queued: the cells belong to a grid that is gone.
            if ((_ground != null && _ground.Grid != _groundGrid) ||
                (_air != null && _air.Grid != _airGrid))
            {
                Cancel();
                return;
            }

            float now = Time.unscaledTime;

            switch (State)
            {
                case Phase.Scanning:
                    Scan();
                    if (_groundQueue.Count > 0 || _airColumns.Count > 0) return;

                    if (DoomedCount == 0)
                    {
                        // Re-seats only: nothing to watch go, so no red and no wait.
                        if (ReseatCount > 0)
                        {
                            Commit();
                            return;
                        }

                        Debug.Log($"[VRMP] Nav support check: all {Total:N0} points supported " +
                                  $"({now - _scanStart:F1} s).");
                        Finish();
                        return;
                    }

                    State = Phase.Holding;
                    _phaseStart = now;
                    return;

                case Phase.Holding:
                    if (now - _phaseStart < HoldSeconds) return;
                    State = Phase.Fading;
                    _phaseStart = now;
                    return;

                case Phase.Fading:
                    float t = Mathf.Clamp01((now - _phaseStart) / FadeSeconds);
                    Shader.SetGlobalFloat(DoomFadeId, 1f - t);
                    if (t < 1f) return;
                    Commit();
                    return;
            }
        }

        /// <summary>
        /// Stop and put everything back as it was: the red marks are cleared and nothing is
        /// removed. Safe to call at any time, busy or not.
        /// </summary>
        public void Cancel()
        {
            if (State != Phase.Idle)
            {
                if (_groundGrid != null)
                    foreach (var cell in _groundDoomed)
                        _groundGrid.SetFlag(cell, NavPointFlags.Doomed, false);

                if (_airGrid != null)
                    foreach (var cell in _airDoomed)
                        if (_airGrid.TryGetSlot(cell, out int slot))
                            _airGrid.SetFlags(slot, _airGrid.GetFlags(slot) & ~AirPointFlags.Doomed);
            }

            Finish();
        }

        // --- Scan -------------------------------------------------------------------------

        private void Scan()
        {
            _clock.Restart();
            long budget = (long)(BudgetMs * Stopwatch.Frequency / 1000f);

            while (_clock.ElapsedTicks < budget)
            {
                if (_groundQueue.Count > 0) CheckGround(_groundQueue.Dequeue());
                else if (_airColumns.Count > 0) CheckAirColumn(_airColumns.Dequeue());
                else return;
            }
        }

        private void CheckGround(NavCell cell)
        {
            Checked++;

            var grid = _groundGrid;
            if (!grid.TryGetSlot(cell, out int slot)) return;

            float y = grid.GetY(slot);
            var world = NavSpace.ToWorld(grid.WorldOf(cell, y));

            if (TryFindSupport(world, _ground.MaxStep * NavSpace.Scale, _ground.SourceMask,
                               out Vector3 surface))
            {
                // Supported — but the surface may have moved up or down a little.
                float surfaceY = NavSpace.ToLocal(surface).y;
                if (Mathf.Abs(surfaceY - y) > ReseatEpsilon)
                {
                    _groundSeat.Add(cell);
                    _groundSeatY.Add(surfaceY);
                }
                return;
            }

            if (InHidden(world)) return;

            _groundDoomed.Add(cell);
            grid.SetFlag(cell, NavPointFlags.Doomed, true);
        }

        /// <summary>
        /// The upward-facing surface within <paramref name="reach"/> (world metres) above or
        /// below this point that is NEAREST to it, in world space. The player's own body does
        /// not count.
        ///
        /// Nearest, not first: RaycastNonAlloc does not sort, and a shelf a step above the
        /// floor must not be mistaken for the floor the point is actually on.
        /// </summary>
        private bool TryFindSupport(Vector3 world, float reach, LayerMask mask, out Vector3 surface)
        {
            surface = world;

            int n = Physics.RaycastNonAlloc(world + Vector3.up * reach, Vector3.down, _hits,
                                            reach * 2f, mask, QueryTriggerInteraction.Ignore);

            float best = float.MaxValue;
            bool found = false;

            for (int i = 0; i < n; i++)
            {
                var c = _hits[i].collider;
                if (c == null || NavSampler.IsIgnored(c)) continue;
                if (_hits[i].normal.y <= 0f) continue;

                float d = Mathf.Abs(_hits[i].point.y - world.y);
                if (d >= best) continue;

                best = d;
                surface = _hits[i].point;
                found = true;
            }

            return found;
        }

        private void CheckAirColumn(Vector2Int col)
        {
            var grid = _airGrid;
            var settings = _air.SamplerSettings();
            float cs = grid.CellSize;

            int n = AirSampler.SampleColumn((col.x + 0.5f) * cs, (col.y + 0.5f) * cs, settings, _gaps);

            // A node is supported when the column still has a gap starting where its floor
            // is. Within the climb a flyer handles, so a block nudged by a centimetre does
            // not cost the navigation on top of it. A column with no floor at all reports
            // its gaps from the volume's bottom, which matches nodes that were made that way.
            float tolerance = Mathf.Max(_air.MaxClimb, cs);

            for (int slot = grid.ColumnHead(col.x, col.y); slot >= 0; slot = grid.NextInColumn(slot))
            {
                Checked++;

                if ((grid.GetFlags(slot) & AirPointFlags.Doomed) != 0) continue;

                float floor = grid.GetFloor(slot);

                // The gap whose floor is NEAREST, so a moved table top is matched to its
                // own new floor and not to the room floor under it.
                int match = -1;
                float best = float.MaxValue;
                for (int i = 0; i < n; i++)
                {
                    float d = Mathf.Abs(_gaps[i].Floor - floor);
                    if (d > tolerance || d >= best) continue;
                    best = d;
                    match = i;
                }

                if (match >= 0)
                {
                    // Supported. Re-seat if the floor moved, or the ceiling did (a block
                    // placed over or lifted off the gap) — an open-sky ceiling is the
                    // volume's top and does not move.
                    var g = _gaps[match];
                    bool sky = (grid.GetFlags(slot) & AirPointFlags.OpenSky) != 0;
                    bool ceilMoved = !(sky && g.OpenSky) &&
                                     Mathf.Abs(g.Ceil - grid.GetCeil(slot)) > ReseatEpsilon;

                    if (best > ReseatEpsilon || ceilMoved || sky != g.OpenSky)
                    {
                        _airSeat.Add(grid.GetCell(slot));
                        _airSeatGap.Add(g);
                    }
                    continue;
                }

                if (InHidden(NavSpace.ToWorld(grid.WorldOf(slot, floor)))) continue;

                _airDoomed.Add(grid.GetCell(slot));
                grid.SetFlags(slot, grid.GetFlags(slot) | AirPointFlags.Doomed);
            }
        }

        // --- Hidden objects ---------------------------------------------------------------

        private void CollectHiddenBounds(float maxStepLocal)
        {
            _hidden.Clear();

            float grow = maxStepLocal * NavSpace.Scale;

            foreach (var root in HiddenObjects.Roots())
            {
                if (root == null) continue;

                // ACTIVE renderers only: an inactive one reports an empty box at the world
                // origin, which grown by the margin below would "protect" points near (0,0,0).
                // Hiding keeps renderers enabled (forceRenderingOff), so their bounds are real.
                foreach (var r in root.GetComponentsInChildren<Renderer>())
                {
                    if (r == null || !r.enabled) continue;

                    // A point sits ON the hidden object's top, so the box is grown by a
                    // step: a point a few millimetres above the top must still count as
                    // standing on it.
                    var b = r.bounds;
                    b.Expand(grow * 2f);
                    _hidden.Add(b);
                }
            }
        }

        private bool InHidden(Vector3 world)
        {
            for (int i = 0; i < _hidden.Count; i++)
                if (_hidden[i].Contains(world)) return true;
            return false;
        }

        // --- Commit -----------------------------------------------------------------------

        private void Commit()
        {
            _burst.Clear();

            int removedGround = _groundDoomed.Count, removedAir = _airDoomed.Count;
            int reseated = ReseatCount;

            IUndoableCommand groundCmd = CommitGround();
            IUndoableCommand airCmd = CommitAir();

            IUndoableCommand cmd = groundCmd != null && airCmd != null
                ? new CompositeCommand(new List<IUndoableCommand> { groundCmd, airCmd })
                : groundCmd ?? airCmd;

            if (cmd != null) GameContext.Get<UndoManager>()?.Record(cmd);

            if (_burst.Count > 0) BlockFx.PlayPoints(_burst);

            Debug.Log($"[VRMP] Nav support check: {removedGround:N0} ground + " +
                      $"{removedAir:N0} air points removed (nothing under them), " +
                      $"{reseated:N0} re-seated (surface moved), " +
                      $"{Total:N0} checked in {Time.unscaledTime - _scanStart:F1} s.");

            Finish();
        }

        // --- Ground commit --------------------------------------------------------------------

        private void TouchGround(NavCell cell)
        {
            if (_gIndex.ContainsKey(cell)) return;

            _gIndex[cell] = _gCells.Count;
            _gCells.Add(cell);

            if (_groundGrid.TryGet(cell, out float y, out float cost, out var flags))
            {
                _gY.Add(y);
                _gCost.Add(cost);
                _gFlags.Add(flags & ~NavPointFlags.Doomed);
            }
            else
            {
                _gY.Add(0f);
                _gCost.Add(float.NaN);   // NavPaintCommand: NaN cost = the point does not exist
                _gFlags.Add(NavPointFlags.None);
            }
        }

        private IUndoableCommand CommitGround()
        {
            var grid = _groundGrid;
            if (grid == null || (_groundDoomed.Count == 0 && _groundSeat.Count == 0)) return null;

            _dirty.Clear();

            foreach (var cell in _groundDoomed)
            {
                if (!grid.TryGetSlot(cell, out int slot)) continue;

                TouchGround(cell);
                _burst.Add(NavSpace.ToWorld(grid.WorldOf(cell, grid.GetY(slot))));
                grid.Remove(cell);
                NavGrid.AddDirtyRing(cell, _dirty);
            }

            for (int i = 0; i < _groundSeat.Count; i++)
            {
                var cell = _groundSeat[i];
                if (!grid.TryGet(cell, out _, out float cost, out var flags)) continue;

                float y = _groundSeatY[i];

                // The Y index only separates layers, so it follows the new height; a point
                // lifted across a layer boundary changes key.
                var key = new NavCell(cell.X, Mathf.FloorToInt(y / grid.CellSize), cell.Z);
                flags &= ~NavPointFlags.Doomed;

                TouchGround(cell);
                TouchGround(key);

                if (key.Equals(cell))
                {
                    grid.Set(cell, y, cost, flags);
                }
                else
                {
                    grid.Remove(cell);

                    // Landed on a point that already exists there: the two merge, and the
                    // one that was there is kept.
                    if (!grid.Contains(key)) grid.Set(key, y, cost, flags);

                    NavGrid.AddDirtyRing(key, _dirty);
                }

                NavGrid.AddDirtyRing(cell, _dirty);
            }

            // Removing or moving a point changes its neighbours' passability.
            foreach (var c in _dirty)
                grid.RecomputePassability(c, _ground.MaxStep, _ground.MinNeighbours);

            int n = _gCells.Count;
            if (n == 0) return null;

            var afterY = new float[n];
            var afterCost = new float[n];
            var afterFlags = new NavPointFlags[n];

            for (int i = 0; i < n; i++)
            {
                if (grid.TryGet(_gCells[i], out float y, out float cost, out var flags))
                {
                    afterY[i] = y;
                    afterCost[i] = cost;
                    afterFlags[i] = flags;
                }
                else afterCost[i] = float.NaN;
            }

            return new NavPaintCommand(grid, _ground.MaxStep, _ground.MinNeighbours, _gCells.ToArray(),
                                       _gY.ToArray(), _gCost.ToArray(), _gFlags.ToArray(),
                                       afterY, afterCost, afterFlags);
        }

        // --- Air commit -----------------------------------------------------------------------

        private void TouchAir(AirGrid grid, NavCell cell)
        {
            if (_aIndex.ContainsKey(cell)) return;

            _aIndex[cell] = _aCells.Count;
            _aCells.Add(cell);

            var state = AirNodeState.Capture(grid, cell);
            state.Flags &= ~AirPointFlags.Doomed;
            _aBefore.Add(state);
        }

        /// <summary>Capture a node and every node linked to it, before any of them changes.
        /// Removing a node drops the link at BOTH ends, so the neighbours change too.</summary>
        private void TouchAirWithLinks(AirGrid grid, NavCell cell)
        {
            if (!grid.TryGetSlot(cell, out int slot)) return;

            TouchAir(grid, cell);

            for (int d = 0; d < 4; d++)
            for (int l = grid.FirstLink(slot, d); l >= 0; l = grid.NextLink(l))
                if (grid.TryGetLink(slot, d, l, out _, out _, out int far))
                    TouchAir(grid, grid.GetCell(far));
        }

        private IUndoableCommand CommitAir()
        {
            var grid = _airGrid;
            if (grid == null || (_airDoomed.Count == 0 && _airSeat.Count == 0)) return null;

            // Everything that will change is captured FIRST, while it is still untouched.
            foreach (var cell in _airDoomed) TouchAirWithLinks(grid, cell);
            foreach (var cell in _airSeat) TouchAirWithLinks(grid, cell);

            foreach (var cell in _airDoomed)
            {
                if (!grid.TryGetSlot(cell, out int slot)) continue;

                _burst.Add(NavSpace.ToWorld(grid.WorldOf(slot, grid.GetFloor(slot))));
                grid.Remove(cell);   // drops its links at both ends
            }

            var settings = _air.SamplerSettings();
            _airTouchCb ??= TouchAir;

            for (int i = 0; i < _airSeat.Count; i++)
            {
                var cell = _airSeat[i];
                if (!grid.TryGetSlot(cell, out int slot)) continue;

                var g = _airSeatGap[i];
                float cost = grid.GetCost(slot);
                var flags = grid.GetFlags(slot) & ~(AirPointFlags.Doomed | AirPointFlags.Passable);
                flags = g.OpenSky ? flags | AirPointFlags.OpenSky : flags & ~AirPointFlags.OpenSky;

                var key = grid.KeyFor(cell.X, cell.Z, g.Floor);
                TouchAir(grid, key);

                grid.Remove(cell);

                // Landed on a node that already exists there: they merge, it is kept.
                if (grid.Contains(key)) continue;
                if (!grid.Set(key, g.Floor, g.Ceil, cost, flags)) continue;
                if (!grid.TryGetSlot(key, out int seated)) continue;

                // The gap changed, so its old links are gone; probe them again with the
                // brush's own rule. New neighbours are captured by the callback before
                // their half of the link is written.
                AirLinker.ProbeLinks(grid, settings, seated, onlyMissing: false, _airTouchCb);
            }

            if (_aCells.Count == 0) return null;

            // The neighbours gained or lost links; their passability is link-based.
            AirPaintCommand.RecomputeAround(grid, _aCells, _air.MinLinks, _airDirty);

            var after = new AirNodeState[_aCells.Count];
            for (int i = 0; i < _aCells.Count; i++)
                after[i] = AirNodeState.Capture(grid, _aCells[i]);

            return new AirPaintCommand(grid, _air.MinLinks, _aCells.ToArray(), _aBefore.ToArray(), after);
        }

        private void Finish()
        {
            _groundQueue.Clear();
            _airColumns.Clear();
            _groundDoomed.Clear();
            _airDoomed.Clear();
            _groundSeat.Clear();
            _groundSeatY.Clear();
            _airSeat.Clear();
            _airSeatGap.Clear();
            _gIndex.Clear();
            _gCells.Clear();
            _gY.Clear();
            _gCost.Clear();
            _gFlags.Clear();
            _aIndex.Clear();
            _aCells.Clear();
            _aBefore.Clear();
            _hidden.Clear();

            _ground = null;
            _air = null;
            _groundGrid = null;
            _airGrid = null;

            // ⚠ BACK TO 1, ALWAYS. Shader globals default to 0, and this one multiplies the
            // alpha of every doomed point: left at 0 after a fade, the next check's red
            // would be invisible.
            Shader.SetGlobalFloat(DoomFadeId, 1f);
            State = Phase.Idle;
        }
    }
}
