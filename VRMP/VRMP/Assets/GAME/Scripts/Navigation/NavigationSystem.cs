// NavigationSystem.cs
// Owns the navigation grid. Resolved through GameContext like every other service here.
//
// THIS NO LONGER USES UNITY'S NAVMESH AT ALL, and that is the point of the rewrite.
//
// The previous version baked a UnityEngine.AI NavMesh, and every attempt to make it
// correct ran into the same wall: Unity exposes 6 of Recast's 15 parameters, and not cell
// height — the one Recast provides specifically for precision in height tests. Measured
// consequences, each confirmed on device:
//
//   - 0.1 m walls rasterise solid only when they happen to align with the voxel grid, so
//     the navmesh went through SOME walls and not others, with no visible pattern;
//   - ceiling panels are double-sided sheets of ZERO thickness enclosing no volume, so
//     "on the bridge" and "under the bridge" were the same voxel and the walkable surface
//     landed on whichever side alignment favoured;
//   - raising vertical precision costs QUADRATIC horizontal work, and the last bake
//     overran the 30 s input-gate timeout without finishing.
//
// So the voxel grid stops deciding. Walkability is decided by raycasts (NavSampler), the
// data is this project's own sparse grid (NavGrid), and each point carries a numeric cost
// so terrain can be normal, difficult or fast.
//
// THE GRID IS OWNED HERE, NOT BY THE CONTROLLER. The controller drives a mode and comes
// and goes with it; the grid outlives that, gets saved into the room file, and is read by
// the renderer whether or not the mode is open.

using UnityEngine;
using VRMP.Core;

namespace VRMP.Navigation
{
    [DisallowMultipleComponent]
    public class NavigationSystem : MonoBehaviour
    {
        [Header("Grid")]
        // ⚠ DEFAULT 0.10, NOT 0.05.
        //
        // 0.05 m is what the feature was specified at and it is reachable — but a 20x20 m
        // room at 0.05 is 160k points (~8 MB, a ~2.7 MB save file) against 40k at 0.10
        // (~1.3 MB, ~340 KB). Starting at the affordable end and dialling down once it is
        // known to work in the headset is the cheaper order to find that out in.
        [Tooltip("Grid spacing in metres. THE detail dial: the smallest navigable feature " +
                 "that can be represented. ⚠ Cost is QUADRATIC — halving this quadruples " +
                 "the points, the memory and the save file. 0.10 is the safe default; " +
                 "0.05 is the specified target once it is proven on device.")]
        [Range(0.02f, 0.5f)]
        [SerializeField] private float _cellSize = 0.10f;

        [Header("Walkability")]
        [Tooltip("Steepest surface something can stand on, in degrees.")]
        [Range(0f, 60f)]
        [SerializeField] private float _maxSlope = 45f;

        [Tooltip("Headroom needed above a surface, in metres.")]
        [Min(0.01f)]
        [SerializeField] private float _agentHeight = 0.2f;

        [Tooltip("How far from a wall a point must stay, in metres. 0 disables the test.")]
        [Min(0f)]
        [SerializeField] private float _agentRadius = 0.1f;

        // ⚠ NOT derived from Agent Height, and that is a bug fix rather than a preference.
        // Derived it was 0.1 m here (agents are 0.2 m tall), which is BELOW the floor
        // brush's own 0.18 m terracing — so every clearance ray hit the ground it was
        // standing on, every sample was rejected as "next to a wall", and the surface came
        // out empty. The two answer different questions and get two settings.
        [Tooltip("Height above the ground the wall-clearance rays are cast from. ⚠ Must " +
                 "be ABOVE the floor brush's Step Size (0.18 m default) or the rays hit " +
                 "the terracing they stand on and reject everything.")]
        [Range(0.05f, 2f)]
        [SerializeField] private float _clearanceProbeHeight = 0.3f;

        [Tooltip("Largest height difference between neighbouring points that still counts " +
                 "as one continuous surface, in metres. This is the step something can " +
                 "climb; beyond it the two points are on different levels.")]
        [Min(0.01f)]
        [SerializeField] private float _maxStep = 0.2f;

        [Tooltip("How many of a point's four neighbours must be reachable for it to count " +
                 "as passable. 0 neighbours is an isolated speck on a step nose; 1 is a " +
                 "dead-end spur; 2 is the minimum that means 'part of a surface'.")]
        [Range(0, 4)]
        [SerializeField] private int _minNeighbours = 2;

        [Header("Sources")]
        // Layer 6 is FromHendsRay and carries EVERY placed block, wall and column despite
        // the name — leaving it out is why an earlier version saw only the floor. Layers 9
        // (OpeningMarkers) and 10 (FingerTip) are markers and must stay out.
        [Tooltip("Layers that count as ground or obstruction. Default: Default(0) + " +
                 "FromHendsRay(6) + Floor(7) + Frames(8) — that is where the room lives. " +
                 "⚠ Never set this to Everything: marker layers would become obstacles.")]
        [SerializeField] private LayerMask _sourceMask =
            (1 << 0) | (1 << 6) | (1 << 7) | (1 << 8);

        // ⚠ THE COLUMN IS DERIVED FROM MAX STEP, NOT A FIXED 3 m.
        //
        // It used to be ±3 m, which is fifteen times the 0.2 m step. Three things went
        // wrong with that, and they compound:
        //
        //   RaycastNonAlloc does NOT stop at the first collider — that is the whole
        //   point of it. A ±3 m column therefore returned every surface in six metres:
        //   the floor, the table above it, the bridge, the ceiling. Each was intersected
        //   and run through the slope, headroom and clearance tests before being thrown
        //   away by the |dy| <= MaxStep check, so nearly all of that work was wasted on
        //   every single column.
        //
        //   The visualisation drew those rays from 3 m up, which is why they looked like
        //   they were coming from the sky.
        //
        //   And a tall column is more likely to overflow the 32-hit buffer, at which
        //   point WHICH layers survive is not even meaningful (RaycastNonAlloc does not
        //   sort).
        //
        // A surface further than a step from the neighbour that spawned the ray cannot be
        // reached from it, so searching further finds only things that will be discarded.
        // The multiplier gives a little room for the ray to start above the surface it is
        // looking for rather than exactly on it.
        [Tooltip("Column height as a MULTIPLE of Max Step. The ray starts this far above " +
                 "the height it is sampling around and ends the same distance below. ⚠ " +
                 "Keep it small: a surface further than one step away cannot be reached " +
                 "from the point that spawned the ray, so a taller column only finds " +
                 "things that get discarded — while still paying to intersect them.")]
        [Range(1.1f, 6f)]
        [SerializeField] private float _columnStepMultiple = 1.5f;

        [Tooltip("Floor for the column height, in metres. Guards a very small Max Step " +
                 "from producing a column too short to clear its own surface.")]
        [Range(0.05f, 1f)]
        [SerializeField] private float _minColumnHalfHeight = 0.12f;

        // ⚠ THE PLAYER IS MADE OF COLLIDERS ON LAYER 0, WHICH IS IN THE SOURCE MASK.
        //
        // The rig and the avatar carry five colliders between them, and layer 0 (Default)
        // has to stay in the mask because loose scenery lives there too. So the rays hit
        // the player's own body — and the seed ray, starting at head height, hit the head
        // and seeded the grid in mid-air above them.
        //
        // Excluding by layer is not available (it would take Default out entirely).
        // Starting the seed below the head fixes that one ray; this keeps the fill from
        // walking back up into the player as it spreads.
        [Tooltip("How far below the head the fill's first ray starts, in metres. ⚠ Must " +
                 "clear the player's own head and shoulder colliders — they sit on layer " +
                 "0, which the source mask includes, so a ray starting at head height " +
                 "hits the player and seeds the grid above them.")]
        [Range(0.1f, 1.5f)]
        [SerializeField] private float _seedHeadClearance = 0.5f;

        [Tooltip("How far DOWN the very first ray of a fill searches, in metres. That one " +
                 "starts at the player's head rather than at known ground, so it needs to " +
                 "reach the floor — every other ray only searches around a height already " +
                 "known to be walkable.")]
        [Range(0.5f, 10f)]
        [SerializeField] private float _seedDropDistance = 3f;

        [Tooltip("Keep only the highest walkable surface each ray finds. On: a thin rug " +
                 "over a floor gives one point rather than two stacked a centimetre " +
                 "apart. Separate levels are still found — the fill discovers a bridge " +
                 "FROM the bridge, not from the ground beneath it.")]
        [SerializeField] private bool _topmostOnly = true;

        /// <summary>The navigation data. Never null after Awake.</summary>
        public NavGrid Grid { get; private set; }

        /// <summary>
        /// How far above and below a sample the column reaches, in metres.
        ///
        /// Public because the brush and the fill both reason about it: a point found
        /// outside this window could not have been reached from the neighbour that
        /// spawned the ray, so the two numbers have to agree.
        /// </summary>
        public float ColumnHalfHeight =>
            Mathf.Max(_maxStep * _columnStepMultiple, _minColumnHalfHeight);

        /// <summary>How far down the fill's seed ray reaches. See the field.</summary>
        public float SeedDropDistance => _seedDropDistance;

        /// <summary>How far below the head the seed ray starts. See the field.</summary>
        public float SeedHeadClearance => _seedHeadClearance;

        public float CellSize => _cellSize;
        public float MaxStep => _maxStep;
        public int MinNeighbours => _minNeighbours;
        public LayerMask SourceMask => _sourceMask;

        private void Awake()
        {
            ClampSettings();
            Grid = new NavGrid(_cellSize);

            // The flying grid rides along on the same object, so it needs no scene edit
            // and exists before RoomSaveManager restores a room into it.
            if (GetComponent<AirNavigationSystem>() == null)
                gameObject.AddComponent<AirNavigationSystem>();
        }

        private void OnValidate() => ClampSettings();

        /// <summary>
        /// Repair settings that cannot work at zero.
        ///
        /// ⚠ THIS FIXED A REAL, FULLY DIAGNOSED FAILURE — mobs that never moved.
        ///
        /// The scene object still carries the SERIALIZED FIELDS OF THE OLD UNITY-NAVMESH
        /// VERSION of this component (_agentRadius, _voxelSize, _bakeHalfExtents...).
        /// Every field of the current rewrite is absent from that data, and Unity gives an
        /// absent field the TYPE DEFAULT rather than the C# initialiser — so they all
        /// loaded as 0.
        ///
        /// What that did, both visible in the device log:
        ///
        ///   _maxStep = 0 — GetNeighbours passes it to TryFindNearestLayer as the height
        ///     tolerance and then demands |dy| <= 0, i.e. EXACT float equality between
        ///     neighbouring surface heights. Almost nothing qualifies, so the flow field
        ///     died after nine cells out of 89 988 ("field has 9 cells") and every mob
        ///     stood still with nowhere downhill to go.
        ///
        ///   _minNeighbours = 0 — passability becomes "walkable >= 0", which is always
        ///     true, so nothing is ever impassable ("89988 -> 89988, 0 impassable
        ///     dropped").
        ///
        /// Clamping here means a scene or prefab authored against an older version of this
        /// component degrades to working defaults instead of silently producing a navmesh
        /// that looks perfect and connects nothing. Inspector values still win wherever
        /// they are meaningful.
        /// </summary>
        private void ClampSettings()
        {
            if (_cellSize < 0.01f) _cellSize = 0.10f;
            if (_maxStep < 0.01f) _maxStep = 0.2f;
            if (_minNeighbours < 1) _minNeighbours = 2;
            if (_maxSlope < 1f) _maxSlope = 45f;
            if (_agentHeight < 0.05f) _agentHeight = 0.2f;
            if (_clearanceProbeHeight < 0.05f) _clearanceProbeHeight = 0.3f;

            // A zero mask sees nothing at all, which produces an empty grid rather than a
            // broken one — different symptom, same cause.
            if (_sourceMask.value == 0)
                _sourceMask = (1 << 0) | (1 << 6) | (1 << 7) | (1 << 8);
        }

        private void OnEnable() => GameContext.Register(this);
        private void OnDisable() => GameContext.Unregister(this);

        /// <summary>
        /// The sampler settings for a column centred on <paramref name="aroundY"/>.
        ///
        /// Built here rather than stored so a setting changed in the inspector during play
        /// takes effect on the next sample — these are values that have to be judged in
        /// the headset, not guessed at in the editor.
        /// </summary>
        public NavSampler.Settings SamplerSettings(float aroundY) => new()
        {
            Mask = _sourceMask,
            MaxSlope = _maxSlope,
            AgentHeight = _agentHeight,
            AgentRadius = _agentRadius,
            ClearanceProbeHeight = _clearanceProbeHeight,
            ColumnTop = aroundY + ColumnHalfHeight,
            ColumnBottom = aroundY - ColumnHalfHeight,
            TopmostOnly = _topmostOnly,
        };

        // --- Flood fill -----------------------------------------------------------------

        [Header("Auto fill")]
        [Tooltip("Milliseconds of raycasting per frame. The fill is spread over frames so " +
                 "the game stays interactive — 2 ms is under a seventh of a 72 Hz frame.")]
        [Range(0.5f, 8f)]
        [SerializeField] private float _fillBudgetMs = 2f;

        [Tooltip("Hard ceiling on rays per frame, on top of the time budget. Catches a " +
                 "pathological room where rays return instantly and the time budget alone " +
                 "would let a single frame cast tens of thousands.")]
        [Range(64, 4096)]
        [SerializeField] private int _fillRayCeiling = 1024;

        [Tooltip("Half-extent of the volume the fill may spread through, in metres, " +
                 "centred on where it started. ⚠ Without this a ramp leading onto the " +
                 "60x60 m default floor slab floods the entire slab.")]
        [SerializeField] private Vector3 _fillHalfExtents = new(15f, 5f, 15f);

        private readonly NavFloodFill _fill = new();
        private float _fillStartedAt;

        /// <summary>True while the auto fill is running.</summary>
        public bool IsFilling => _fill.State == NavFloodFill.Status.Running;

        /// <summary>Rays cast by the fill in progress.</summary>
        public int RaysCast => _fill.RaysCast;

        /// <summary>Seconds the fill in progress has been running.</summary>
        public float FillSeconds => IsFilling ? Time.realtimeSinceStartup - _fillStartedAt : 0f;

        /// <summary>Rays and seconds the LAST completed fill took. Shown when idle so the
        /// player can judge whether the current cell size is affordable.</summary>
        public int LastFillRays { get; private set; }
        public float LastFillSeconds { get; private set; }

        /// <summary>
        /// Start growing the grid outward from <paramref name="from"/>.
        ///
        /// ADDITIVE, NOT DESTRUCTIVE. The fill only creates points where none exist, so
        /// anything already painted by hand survives it — which is what lets the two ways
        /// of building compose instead of competing.
        /// </summary>
        public bool BeginFill(Vector3 fromWorld)
        {
            if (IsFilling) return false;

            // The grid lives in pivot space (NavSpace); the head is a world point.
            var from = NavSpace.ToLocal(fromWorld);
            var bounds = new Bounds(from, _fillHalfExtents * 2f);

            _fillStartedAt = Time.realtimeSinceStartup;

            if (!_fill.Begin(this, from, bounds)) return false;

            Debug.Log($"[VRMP] NavigationSystem: fill started at {from:F2}, " +
                      $"volume {bounds.size:F1} m, cell {_cellSize:F3} m.");
            return true;
        }

        public void CancelFill() => _fill.Cancel();

        private void Update()
        {
            if (!IsFilling) return;

            var status = _fill.Step(_fillBudgetMs, _fillRayCeiling);
            if (status == NavFloodFill.Status.Running) return;

            LastFillRays = _fill.RaysCast;
            LastFillSeconds = Time.realtimeSinceStartup - _fillStartedAt;

            // Passability is derived, so it is computed ONCE at the end rather than per
            // point as the fill runs: a point's neighbours may not exist yet while the
            // frontier is still moving, and recomputing as we go would mark most of the
            // edge impassable and then have to undo it.
            RecomputeAll();

            Debug.Log($"[VRMP] NavigationSystem: fill {status} — {_fill.RaysCast:N0} rays, " +
                      $"{_fill.PointsAdded:N0} points added, grid holds {Grid.Count:N0}, " +
                      $"{LastFillSeconds:F1} s.");

            _fill.Reset();
        }

        /// <summary>Throw the grid away.</summary>
        public void Clear()
        {
            Grid.Clear();
            Debug.Log("[VRMP] NavigationSystem: grid cleared.");
        }

        /// <summary>
        /// Recompute passability over the whole grid.
        ///
        /// The ONLY legitimate global pass — it belongs to loading and to a cell-size
        /// change. A brush stroke recomputes its own dirty set and nothing more, because a
        /// global pass is every point times sixteen lookups and would drop the frame.
        /// </summary>
        public void RecomputeAll()
        {
            Grid.RecomputePassabilityAll(_maxStep, _minNeighbours);
        }

        /// <summary>
        /// Finish editing: make the grid as cheap as it can be for play.
        ///
        /// Called when navigation mode closes. Three things happen, and each is safe to
        /// repeat — leaving and re-entering the mode must not degrade the mesh.
        ///
        /// 1. Passability is recomputed globally. A brush stroke only ever recomputes its
        ///    own dirty ring, which is right for a 72 Hz edit loop but means the last
        ///    stroke's ring is the only fresh part. This is the one moment a global pass
        ///    is affordable, and it guarantees what ships is consistent.
        ///
        /// 2. Points that are still impassable are DROPPED. They are a recording of where
        ///    the rays found something unwalkable, which is useful while painting and dead
        ///    weight afterwards: nothing can path through them, so every one is a point
        ///    A* pays to look at and reject, and a quad the overlay pays to draw.
        ///
        /// 3. The result is logged, because "the mesh got smaller" should be a number the
        ///    player can see rather than something they have to trust.
        /// </summary>
        public void BakeForPlay()
        {
            if (Grid == null || Grid.Count == 0) return;

            int before = Grid.Count;

            RecomputeAll();
            int removed = Grid.RemoveImpassable();

            // ⚠ REMOVING POINTS CHANGES THEIR NEIGHBOURS' NEIGHBOUR COUNTS, so passability
            // has to be judged again afterwards. Without this a point that only qualified
            // because two impassable specks sat next to it stays marked passable, and A*
            // would route an agent onto a spur that leads nowhere.
            //
            // One extra pass is enough: the second pass can only ever REMOVE support, and
            // anything it demotes is left in place rather than cascading. A point marked
            // impassable is still skipped by every query, so the data stays correct — it
            // is merely not as small as a full fixpoint would make it.
            if (removed > 0) RecomputeAll();

            Debug.Log($"[VRMP] Navigation baked: {before} -> {Grid.Count} points " +
                      $"({removed} impassable dropped).");
        }

        // --- Save -----------------------------------------------------------------------

        /// <summary>Snapshot the grid for the room file. Null when there is nothing to
        /// save, so an empty grid costs no bytes.</summary>
        public Save.NavSaveData CaptureSave()
        {
            if (Grid == null || Grid.Count == 0) return null;

            // Pivot space: the grid follows the room, so the file does too (NavSpace).
            return new Save.NavSaveData
            {
                grid = Save.NavCodec.Encode(Grid),
                space = Save.NavSaveData.PivotSpace,
            };
        }

        /// <summary>
        /// Restore from the room file.
        ///
        /// Null data is NOT an error: a room saved before navigation existed simply has no
        /// field, JsonUtility leaves it null, and the grid stays empty. That is what makes
        /// the format change backward compatible without a version bump.
        /// </summary>
        public void ApplySave(Save.NavSaveData data)
        {
            if (Grid == null) Grid = new NavGrid(_cellSize);

            CancelFill();

            if (data == null || string.IsNullOrEmpty(data.grid))
            {
                Grid.Clear();
                return;
            }

            if (!Save.NavCodec.Decode(data.grid, Grid))
            {
                Grid.Clear();
                return;
            }

            if (data.space != Save.NavSaveData.PivotSpace)
                Debug.LogWarning("[VRMP] NavigationSystem: this room's navigation was saved in " +
                                 "WORLD space (before it followed the room) and is loaded as-is. " +
                                 "If it sits off the room, clear and bake it again — the next " +
                                 "save stores it relative to the room.");

            // Passability is derived and deliberately not stored, so it is rebuilt here.
            // This is the ONE legitimate global pass — and it doubles as a structural
            // check on the file.
            RecomputeAll();

            if (!Mathf.Approximately(Grid.CellSize, _cellSize))
            {
                Debug.LogWarning($"[VRMP] NavigationSystem: the save was written at " +
                                 $"{Grid.CellSize:F3} m cells, not the current " +
                                 $"{_cellSize:F3} m. Loaded at the saved size — " +
                                 "re-gridding would be lossy. Re-fill to change it.");
                _cellSize = Grid.CellSize;
            }

            Debug.Log($"[VRMP] NavigationSystem: loaded {Grid.Count:N0} navigation points " +
                      $"at {Grid.CellSize:F3} m.");
        }

        // --- Diagnostics ----------------------------------------------------------------

        /// <summary>
        /// Fill a small patch under the player, for checking that the renderer works
        /// before anything real writes data.
        ///
        /// This exists because of a lesson from the previous iteration: with nothing
        /// visible, every bug downstream is invisible too, and three device builds were
        /// spent guessing which stage was broken. Seed a patch, look at it in the headset,
        /// and only then wire up the real generator.
        /// </summary>
        public int SeedTestPatch(Vector3 centreWorld, int halfExtentCells = 10)
        {
            Physics.SyncTransforms();

            var centre = NavSpace.ToLocal(centreWorld);   // pivot space — see NavSpace

            var settings = SamplerSettings(centre.y);
            var results = new NavSampler.Sample[8];
            int added = 0;

            for (int dz = -halfExtentCells; dz <= halfExtentCells; dz++)
            {
                for (int dx = -halfExtentCells; dx <= halfExtentCells; dx++)
                {
                    float wx = centre.x + dx * _cellSize;
                    float wz = centre.z + dz * _cellSize;

                    int n = NavSampler.SampleColumn(wx, wz, settings, results);

                    for (int i = 0; i < n; i++)
                    {
                        var cell = NavCell.FromWorld(results[i].Point, _cellSize);
                        if (Grid.Set(cell, results[i].Point.y, 1f, NavPointFlags.Auto))
                            added++;
                    }
                }
            }

            RecomputeAll();

            Debug.Log($"[VRMP] NavigationSystem: seeded {added} test points around " +
                      $"{centre:F2} at {_cellSize:F3} m spacing. Grid holds {Grid.Count}.");

            return added;
        }
    }
}
