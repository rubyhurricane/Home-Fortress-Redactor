// AirNavigationSystem.cs
// Owns the FLYING grid. The air twin of NavigationSystem: resolved through GameContext,
// outlives the navigation mode, saved into the room file, read by flyers during play.
//
// IT ADDS ITSELF. NavigationSystem.Awake attaches one to its own GameObject when the scene
// has none, so the feature needs no scene edit — and therefore every field below loads
// with its C# initialiser rather than a serialized zero. ClampSettings still guards the
// case where someone does add it by hand to an older prefab (see NavigationSystem).

using UnityEngine;
using VRMP.Core;

namespace VRMP.Navigation
{
    [DisallowMultipleComponent]
    public class AirNavigationSystem : MonoBehaviour
    {
        [Header("Grid")]
        [Tooltip("Grid spacing in metres. 0.10 matches wall thickness, which is what makes " +
                 "windows show up reliably. ⚠ Cost is quadratic.")]
        [Range(0.05f, 0.5f)]
        [SerializeField] private float _cellSize = 0.10f;

        [Header("Flyer")]
        [Tooltip("Flyer diameter, metres. Gaps and passages lower or narrower than this " +
                 "are not flyable, and every link stays this far off the walls.")]
        [Range(0.05f, 2f)]
        [SerializeField] private float _agentSize = 0.3f;

        [Tooltip("Margin kept off ceilings when probing links, metres.")]
        [Range(0.01f, 0.3f)]
        [SerializeField] private float _skin = 0.05f;

        [Tooltip("How far a flyer's body stays above any floor, metres. Anything lower than " +
                 "this between two columns is simply flown over — see AirSampler's header.")]
        [Range(0f, 1f)]
        [SerializeField] private float _groundClearance = AirSampler.DefaultGroundClearance;

        [Tooltip("Floor-height difference between neighbours that a flyer just flies over, " +
                 "metres — its 'step', far above a walker's. Up to this the overlay draws one " +
                 "continuous grid over the obstacle; beyond it (a wall top, a roof) the " +
                 "crossing is a passage to another level.")]
        [Range(0.2f, 3f)]
        [SerializeField] private float _maxClimb = 1.0f;

        [Tooltip("Smallest vertical slice a blocked link is subdivided to, metres. The " +
                 "resolution at which a window's sill and lintel are found.")]
        [Range(0.02f, 0.5f)]
        [SerializeField] private float _sliceStep = 0.1f;

        [Tooltip("Cruising height above the floor, metres. Where something (a roof edge, a " +
                 "shelf) splits the air between two columns, the link crosses at the part " +
                 "nearest this height — see AirSampler's header.")]
        [Range(0.3f, 3f)]
        [SerializeField] private float _preferredHeight = AirSampler.DefaultPreferredHeight;

        [Tooltip("Links a node needs to count as flyable. 1 = anything connected.")]
        [Range(1, 4)]
        [SerializeField] private int _minLinks = 1;

        [Header("Sources")]
        [Tooltip("Layers that are room geometry. Same as the ground grid: Default(0) + " +
                 "FromHendsRay(6) + Floor(7) + Frames(8). ⚠ Never Everything.")]
        [SerializeField] private LayerMask _sourceMask = (1 << 0) | (1 << 6) | (1 << 7) | (1 << 8);

        [Header("Auto fill")]
        [Tooltip("Half-extent of the volume the fill may spread through, metres, centred on " +
                 "the player's head. ⚠ Its TOP is the sky: open-sky nodes reach up to it.")]
        [SerializeField] private Vector3 _fillHalfExtents = new(15f, 6f, 15f);

        [Tooltip("Milliseconds of physics queries per frame.")]
        [Range(0.5f, 8f)]
        [SerializeField] private float _fillBudgetMs = 2f;

        [Tooltip("Hard ceiling on queries per frame, on top of the time budget.")]
        [Range(64, 8192)]
        [SerializeField] private int _fillQueryCeiling = 2048;

        /// <summary>The flying-navigation data. Never null after Awake.</summary>
        public AirGrid Grid { get; private set; }

        public float CellSize => _cellSize;
        public float AgentSize => _agentSize;
        public float GroundClearance => _groundClearance;
        public float MaxClimb => _maxClimb;
        public int MinLinks => _minLinks;
        public LayerMask SourceMask => _sourceMask;

        /// <summary>
        /// The top and bottom of the volume the last fill ran in. The brush uses them so a
        /// column it paints has the same "sky" as the columns the fill found around it — a
        /// painted node whose ceiling is lower than its neighbours' would not link to them.
        /// </summary>
        public float VolumeTop { get; private set; } = 8f;
        public float VolumeBottom { get; private set; } = -4f;

        private void Awake()
        {
            ClampSettings();
            Grid = new AirGrid(_cellSize);
        }

        private void OnValidate() => ClampSettings();

        private void ClampSettings()
        {
            if (_cellSize < 0.01f) _cellSize = 0.10f;
            if (_agentSize < 0.05f) _agentSize = 0.3f;
            if (_skin < 0.005f) _skin = 0.05f;
            if (_sliceStep < 0.01f) _sliceStep = 0.1f;
            if (_preferredHeight < 0.1f) _preferredHeight = AirSampler.DefaultPreferredHeight;
            if (_groundClearance < 0f) _groundClearance = AirSampler.DefaultGroundClearance;
            if (_maxClimb < 0.2f) _maxClimb = 1.0f;
            if (_minLinks < 1) _minLinks = 1;
            if (_fillHalfExtents.x < 1f || _fillHalfExtents.y < 1f || _fillHalfExtents.z < 1f)
                _fillHalfExtents = new Vector3(15f, 6f, 15f);
            if (_fillBudgetMs < 0.1f) _fillBudgetMs = 2f;
            if (_fillQueryCeiling < 16) _fillQueryCeiling = 2048;
            if (_sourceMask.value == 0) _sourceMask = (1 << 0) | (1 << 6) | (1 << 7) | (1 << 8);
        }

        private void OnEnable() => GameContext.Register(this);
        private void OnDisable() => GameContext.Unregister(this);

        /// <summary>Sampler settings for the current volume.</summary>
        public AirSampler.Settings SamplerSettings() => new()
        {
            Mask = _sourceMask,
            Top = VolumeTop,
            Bottom = VolumeBottom,
            AgentSize = _agentSize,
            Skin = _skin,
            SliceStep = _sliceStep,
            CellSize = Grid != null ? Grid.CellSize : _cellSize,
            PreferredHeight = _preferredHeight,
            GroundClearance = _groundClearance,
        };

        // --- Fill -----------------------------------------------------------------------

        private readonly AirFloodFill _fill = new();
        private float _fillStartedAt;

        public bool IsFilling => _fill.State == AirFloodFill.Status.Running;
        public int QueriesCast => AirSampler.QueryCount;
        public float FillSeconds => IsFilling ? Time.realtimeSinceStartup - _fillStartedAt : 0f;
        public int LastFillQueries { get; private set; }
        public float LastFillSeconds { get; private set; }

        /// <summary>Start growing the flying grid from the player's head. Additive.</summary>
        public bool BeginFill(Vector3 headWorld)
        {
            if (IsFilling) return false;

            // The grid and its volume live in pivot space (NavSpace).
            var head = NavSpace.ToLocal(headWorld);

            VolumeTop = head.y + _fillHalfExtents.y;
            VolumeBottom = head.y - _fillHalfExtents.y;

            var bounds = new Bounds(head, _fillHalfExtents * 2f);
            _fillStartedAt = Time.realtimeSinceStartup;

            if (!_fill.Begin(Grid, SamplerSettings(), head, bounds)) return false;

            Debug.Log($"[VRMP] AirNavigationSystem: fill started at {head:F2}, volume " +
                      $"{bounds.size:F1} m, cell {Grid.CellSize:F3} m, flyer {_agentSize:F2} m.");
            return true;
        }

        public void CancelFill() => _fill.Cancel();

        private void Update()
        {
            // The brush reports refused links as it paints; a fill prints its summary once,
            // at the end, so its thousands of legitimate wall refusals do not flood the log.
            if (!IsFilling)
            {
                AirNavDiagnostics.Flush();
                return;
            }

            var status = _fill.Step(_fillBudgetMs, _fillQueryCeiling);
            if (status == AirFloodFill.Status.Running) return;

            AirNavDiagnostics.Flush(force: true);

            LastFillQueries = _fill.QueriesCast;
            LastFillSeconds = Time.realtimeSinceStartup - _fillStartedAt;

            RecomputeAll();

            Debug.Log($"[VRMP] AirNavigationSystem: fill {status} — {LastFillQueries:N0} queries, " +
                      $"{_fill.PointsAdded:N0} nodes added, grid holds {Grid.Count:N0}, " +
                      $"{LastFillSeconds:F1} s.");

            _fill.Reset();
        }

        public void Clear()
        {
            CancelFill();
            Grid.Clear();
            Debug.Log("[VRMP] AirNavigationSystem: grid cleared.");
        }

        public void RecomputeAll() => Grid.RecomputePassabilityAll(_minLinks);

        /// <summary>
        /// Finish editing: drop nodes nothing can fly into. Same contract as
        /// NavigationSystem.BakeForPlay — safe to repeat, logged.
        /// </summary>
        public void BakeForPlay()
        {
            if (Grid == null || Grid.Count == 0) return;

            int before = Grid.Count;

            RecomputeAll();
            int removed = Grid.RemoveImpassable();

            // Removing a node removes its links, so a neighbour that leaned on it alone is
            // now linkless. One more pass marks those; see NavigationSystem.BakeForPlay.
            if (removed > 0) RecomputeAll();

            Debug.Log($"[VRMP] Air navigation baked: {before} -> {Grid.Count} nodes " +
                      $"({removed} unreachable dropped).");
        }

        // --- Save -----------------------------------------------------------------------

        public Save.AirNavSaveData CaptureSave()
        {
            if (Grid == null || Grid.Count == 0) return null;

            return new Save.AirNavSaveData
            {
                grid = Save.AirCodec.Encode(Grid),
                volumeTop = VolumeTop,
                volumeBottom = VolumeBottom,
                space = Save.NavSaveData.PivotSpace,   // follows the room — see NavSpace
            };
        }

        /// <summary>Restore from the room file. Null is not an error — a room saved before
        /// flying navigation existed simply has no field.</summary>
        public void ApplySave(Save.AirNavSaveData data)
        {
            if (Grid == null) Grid = new AirGrid(_cellSize);

            CancelFill();

            if (data == null || string.IsNullOrEmpty(data.grid) || !Save.AirCodec.Decode(data.grid, Grid))
            {
                Grid.Clear();
                return;
            }

            if (data.space != Save.NavSaveData.PivotSpace)
                Debug.LogWarning("[VRMP] AirNavigationSystem: this room's flying navigation was " +
                                 "saved in WORLD space (before it followed the room) and is loaded " +
                                 "as-is. If it sits off the room, clear and bake it again.");

            if (data.volumeTop > data.volumeBottom)
            {
                VolumeTop = data.volumeTop;
                VolumeBottom = data.volumeBottom;
            }

            RecomputeAll();

            Debug.Log($"[VRMP] AirNavigationSystem: loaded {Grid.Count:N0} flying nodes at " +
                      $"{Grid.CellSize:F3} m.");
        }
    }
}
