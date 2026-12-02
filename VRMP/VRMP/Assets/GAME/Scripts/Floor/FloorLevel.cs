// FloorLevel.cs
// One storey of the floor: owns a FloorMeshData, the Mesh generated from it, and
// the MeshCollider the rest of the game raycasts against.
//
// ⚠ THE SAME RULE AS WallOpenings: only ever assign MeshFilter.sharedMesh, never
// .mesh. Writing .mesh on a filter clones whatever it points at and leaks a mesh
// per assignment — here that would be once per brush frame.
//
// THE TRANSFORM STAYS AT IDENTITY. All height lives in the mesh vertices, offset
// by BaseHeight. Nothing in this feature moves a transform in response to a mesh
// change, which is what keeps it clear of the reactive-transform loop that has
// caused native stack overflows on-device before.
//
// COLLIDER COOKING IS THE EXPENSIVE PART (8-40 ms for a few thousand triangles,
// against an 11-14 ms frame budget). Rebuild(withCollider: false) every frame
// during a stroke; Rebuild(withCollider: true) exactly once when the trigger is
// released.

using UnityEngine;
using VRMP.Floor.Geometry;

namespace VRMP.Floor
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(MeshFilter))]
    [RequireComponent(typeof(MeshRenderer))]
    public class FloorLevel : MonoBehaviour
    {
        [Tooltip("0 = ground floor. Negative values are basements.")]
        [SerializeField] private int _levelIndex;

        [Tooltip("World Y of this storey's nominal plane. Vertex heights are relative to it.")]
        [SerializeField] private float _baseHeight;

        [Tooltip("Edge length of the starting grid, in metres. THIS IS THE SCULPTING " +
                 "RESOLUTION: nothing subdivides the floor at runtime any more, so the " +
                 "grid is exactly the set of points the brush can move. " +
                 "Cost is quadratic, and it is the main performance dial: 2 m over " +
                 "60x60 is ~0.9k vertices, 1 m is ~3.7k, 0.5 m is ~14.6k. " +
                 "Set 0 for a single flat quad, which cannot be sculpted at all. " +
                 "OVERWRITTEN AT RUNTIME by FloorSystem's Grid Cell for every level " +
                 "it creates or adopts, and by the saved value for a loaded one — " +
                 "tune it there, not here.")]
        [SerializeField] private float _gridCell = 0.5f;

        [Tooltip("Diagnostic: emit unshared vertices with face normals instead of " +
                 "smoothing runs. Ship this OFF — it exists to tell a shading bug " +
                 "in the run decomposition apart from one in the geometry.")]
        [SerializeField] private bool _forceFlatShading;

        [Tooltip("The room's own floor — the one the room alignment sets. It can be " +
                 "sculpted, grown, cut and lifted, but never removed. Exactly one level " +
                 "carries this; FloorSystem.EnsureBase picks the lowest when none does.")]
        [SerializeField] private bool _isBase;

        /// <summary>
        /// Raised when a level's collider has been re-cooked, i.e. when the surface
        /// settled after an edit (a brush stroke ends, an undo, a load). Not raised per
        /// brush frame — that would make every listener pay for every frame of a stroke.
        /// Things that stand on the floor use it to re-derive what depends on its shape.
        /// </summary>
        public static event System.Action<FloorLevel> SurfaceChanged;

        public int LevelIndex { get => _levelIndex; set => _levelIndex = value; }

        /// <summary>The room's base floor: never removed. See _isBase.</summary>
        public bool IsBase { get => _isBase; set => _isBase = value; }
        public float BaseHeight { get => _baseHeight; set => _baseHeight = value; }
        /// <summary>Starting grid spacing, in metres. Read by the highlight so the
        /// drawn guides line up with the vertices the brush actually moves.</summary>
        public float GridCell
        {
            get => _gridCell;
            // Set by FloorSystem when it creates or adopts a level, and by the codec
            // from the saved record. Only affects FUTURE seeding and growth: the
            // existing triangulation is not resampled.
            set => _gridCell = value;
        }

        /// <summary>
        /// True while this level still holds the placeholder it seeded for ITSELF in
        /// Awake from the mesh baked into the scene — i.e. nothing real has been put
        /// in it yet. FloorSystem replaces exactly those at Start with a small slab
        /// at the current grid density; a level decoded from a save or seeded by the
        /// system is never touched.
        /// </summary>
        public bool HoldsScenePlaceholder { get; private set; }

        /// <summary>Called by the codec once a saved record has been applied.</summary>
        public void MarkLoaded() => HoldsScenePlaceholder = false;

        /// <summary>The triangulation. Tools mutate this, then call Rebuild.</summary>
        public FloorMeshData Data { get; private set; }

        public Mesh GeneratedMesh => _generated;

        private Mesh _generated;

        // True when _generated is a mesh WE allocated, and therefore ours to destroy.
        // A mesh adopted from the scene belongs to the scene: destroying it would
        // take the floor with it on the next load.
        private bool _ownsMesh;
        private MeshFilter _filter;
        private MeshCollider _collider;

        // Topology version the render mesh was last FULLY built at. When it has not
        // moved, a brush stroke can take the cheap positions-only path.
        private int _builtTopology = -1;
        private bool _everBuilt;

        /// <summary>Sorting order of every storey's surface: below its wireframe
        /// (one above this) and below the menus (0). See Awake.</summary>
        public const int SurfaceSortingOrder = -2;

        private void Awake()
        {
            _filter = GetComponent<MeshFilter>();
            _collider = GetComponent<MeshCollider>();

            // DRAW ORDER: surface, then its wireframe, then the menus. All three sit
            // in transparent queue 3000, which on its own leaves them to distance
            // sorting. The wire used to escape that by living in Overlay — which also
            // drew it over every menu panel. Equal queues plus these sorting orders
            // fix the order whichever of the two Unity weighs first.
            // See FloorWireOverlay.EnsureChild.
            GetComponent<MeshRenderer>().sortingOrder = SurfaceSortingOrder;
            Data ??= new FloorMeshData();

            // Repair the collider's layer filters on EVERY level, including one that
            // was authored in the editor and merely loaded with the scene.
            //
            // This has to happen here rather than only in RefreshCollider, because
            // RefreshCollider runs on a rebuild — and a level saved into the scene
            // never rebuilds on its own. The filters were baked into the scene file
            // with the broken values a runtime AddComponent gave them, so without
            // this the floor stays invisible to Physics.Raycast for the whole
            // session. Observed on-device as "the tool ray reports aim=NONE while
            // the floor renders perfectly".
            NormaliseColliderFilters();

            // ADOPT A MESH AUTHORED INTO THE SCENE.
            //
            // A level created in the editor (via the Create Ground Level context
            // menu) has its mesh saved in the scene file, but `_generated` — the
            // runtime-owned mesh — is null until something calls Rebuild. Since such
            // a level never rebuilds on its own, RefreshCollider's first line
            // (`if (_generated == null) return;`) returned immediately and the
            // collider was never re-cooked into the physics scene.
            //
            // The result was a floor that renders perfectly and does not exist to
            // Physics.Raycast: on-device, an UNMASKED ray straight down from
            // y = 0.48 through a 60x60 floor at y = 0 reported hitting nothing at
            // all. Adopting the scene mesh here makes the level self-sufficient
            // whether it was authored or generated.
            if (_generated == null && _filter != null && _filter.sharedMesh != null &&
                Data.VertexCount == 0)
            {
                // RESEED AND REBUILD — do not adopt the baked mesh as-is.
                //
                // An earlier version took _filter.sharedMesh, handed it to the
                // collider, and marked the level up to date. That kept whatever was
                // baked into the scene, INCLUDING ITS BUGS: the mesh saved before the
                // winding fix has downward-facing triangles, and since nothing ever
                // rebuilt it, the corrected builder never ran. On-device the collider
                // still reported n=(0,-1,0) after the fix was in the build.
                //
                // Only the FOOTPRINT is taken from the baked mesh. The triangulation
                // is reseeded from it and the mesh regenerated by the current code,
                // so an authored level is identical to a freshly created one.
                Bounds b = _filter.sharedMesh.bounds;
                if (_gridCell > 0f)
                    Data.SeedGrid(b.min.x, b.min.z, b.max.x, b.max.z, _baseHeight, _gridCell);
                else
                    Data.SeedQuad(b.min.x, b.min.z, b.max.x, b.max.z, _baseHeight);
                _builtTopology = -1;
                Rebuild(withCollider: true);

                HoldsScenePlaceholder = true;
            }
        }

        /// <summary>
        /// Force the collider to take part in every physics query.
        ///
        /// A MeshCollider created by AddComponent at runtime comes up with BOTH
        /// includeLayers and excludeLayers set to every layer (0xFFFFFFFF). Exclude
        /// wins, so the collider answers nothing — while rendering normally, which is
        /// what makes it so hard to see. An editor-authored collider defaults to 0.
        /// </summary>
        private void NormaliseColliderFilters()
        {
            if (_collider == null) return;
            _collider.includeLayers = 0;
            _collider.excludeLayers = 0;
        }

        private void OnDestroy()
        {
            // Generated meshes are not garbage collected. One leaked per level per
            // session is a slow bleed on a Quest.
            //
            // Only destroy a mesh we allocated: a level authored in the editor hands
            // us the scene's own mesh, and destroying that would delete the floor
            // from the scene asset.
            if (_ownsMesh && _generated != null) Destroy(_generated);
        }

        /// <summary>Replace the triangulation wholesale (load, undo, or reseed).</summary>
        public void SetData(FloorMeshData data)
        {
            Data = data ?? new FloorMeshData();
            _builtTopology = -1;
            Rebuild(withCollider: true);
        }

        /// <summary>Seed this level as a flat slab spanning the given XZ rectangle.</summary>
        public void SeedFlat(float minX, float minZ, float maxX, float maxZ)
        {
            Data ??= new FloorMeshData();

            if (_gridCell > 0f)
            {
                // SNAP THE RECTANGLE OUTWARD TO THE GLOBAL CELL LATTICE.
                //
                // Every fresh slab starts on the lattice anchored at the world
                // origin, so storeys line up with each other and with the ground
                // floor. GrowDisc no longer depends on it — it reads the lattice off
                // the floor's own vertices, which is what lets a floor keep growing
                // after the two-handed move — but before that it assumed the origin
                // lattice outright, and a slab seeded half a cell off grew every
                // cell with its own duplicate corners, meeting the old floor along a
                // crack.
                //
                // Rounding outward rather than to nearest also guarantees the slab is
                // never smaller than asked for.
                minX = Mathf.Floor(minX / _gridCell) * _gridCell;
                minZ = Mathf.Floor(minZ / _gridCell) * _gridCell;
                maxX = Mathf.Ceil(maxX / _gridCell) * _gridCell;
                maxZ = Mathf.Ceil(maxZ / _gridCell) * _gridCell;

                Data.SeedGrid(minX, minZ, maxX, maxZ, _baseHeight, _gridCell);
            }
            else
                Data.SeedQuad(minX, minZ, maxX, maxZ, _baseHeight);

            _builtTopology = -1;
            Rebuild(withCollider: true);
            HoldsScenePlaceholder = false;
        }

        /// <summary>
        /// Regenerate the render mesh, and optionally the collider.
        ///
        /// Pass withCollider: false for every frame of a brush stroke and true once
        /// on release — cooking a MeshCollider costs an order of magnitude more than
        /// everything else here combined.
        /// </summary>
        public void Rebuild(bool withCollider)
        {
            using var guard = VRMP.Core.RecursionGuard.Enter("FloorLevel.Rebuild");
            if (guard.TooDeep) return;

            if (_filter == null) _filter = GetComponent<MeshFilter>();
            if (Data == null) return;

            if (_generated == null)
            {
                _generated = new Mesh { name = $"FloorLevel_{_levelIndex}" };
                _generated.MarkDynamic();   // rebuilt constantly during a stroke
                _ownsMesh = true;
            }

            bool topologyChanged = Data.TopologyVersion != _builtTopology;

            if (!_everBuilt || topologyChanged)
            {
                FloorMeshBuilder.Build(_generated, Data, _forceFlatShading);
                _builtTopology = Data.TopologyVersion;
                _everBuilt = true;
            }
            else
            {
                // A brush stroke never changes topology, so the index buffer and UVs
                // are still valid and only positions and normals need rewriting.
                FloorMeshBuilder.UpdatePositions(_generated, Data, _forceFlatShading);
            }

            // sharedMesh, never .mesh — see the file header.
            _filter.sharedMesh = _generated;

            // The wireframe overlay traces the SAME triangulation, so it is rebuilt
            // in lockstep here rather than polled. A brush stroke moves vertices
            // without changing topology, but the wire's coordinates still move —
            // hence force: true whenever the surface itself was touched.
            RebuildWire();

            if (withCollider) RefreshCollider();
        }

        /// <summary>
        /// Re-cook the MeshCollider from the current mesh.
        ///
        /// The null assignment is mandatory, not defensive: Rebuild writes new
        /// geometry into the SAME Mesh instance, and MeshCollider caches its cooked
        /// data until sharedMesh is assigned again. Skipping it leaves the collider
        /// on the previous shape — you fall through a mound you can see. Same lesson
        /// as WallColliderBuilder.
        /// </summary>
        public void RefreshCollider()
        {
            if (_generated == null) return;
            if (_collider == null)
            {
                _collider = GetComponent<MeshCollider>();
                if (_collider == null) _collider = gameObject.AddComponent<MeshCollider>();
            }

            // See NormaliseColliderFilters: a runtime-created collider excludes every
            // layer and answers no query at all.
            NormaliseColliderFilters();

            // COOKING OPTIONS ARE LEFT ALONE, DELIBERATELY.
            //
            // An earlier version set this to UseFastMidphase on its own, reasoning
            // that the generated mesh is clean by construction so mesh cleaning and
            // vertex welding were wasted work. That produced a collider with correct
            // bounds, enabled, on the right layer — which answered NO query at all.
            // On-device an unmasked ray straight down through a 60x60 floor reported
            // hitting nothing.
            //
            // Unity's default is the full set (EnableMeshCleaning |
            // WeldColocatedVertices | CookForFasterSimulation | UseFastMidphase);
            // stripping it to one flag leaves the cook without what it needs. Note
            // WallColliderBuilder — which has always worked — never touches this
            // property either. If cook time ever becomes a measured problem, profile
            // it first and change one flag at a time.
            //
            // Assigned rather than merely left unset, because a level authored while
            // the old code ran has the broken value (16) saved into the scene file,
            // and that would otherwise persist for the life of the object.
            _collider.cookingOptions = MeshColliderCookingOptions.EnableMeshCleaning
                                     | MeshColliderCookingOptions.WeldColocatedVertices
                                     | MeshColliderCookingOptions.CookForFasterSimulation
                                     | MeshColliderCookingOptions.UseFastMidphase;

            // A convex hull would fill every hole straight back in.
            _collider.convex = false;

            _collider.sharedMesh = null;
            _collider.sharedMesh = _generated;

            // PUSH THE COLLIDER INTO THE PHYSICS SCENE.
            //
            // This project runs with Auto Sync Transforms OFF
            // (ProjectSettings/DynamicsManager.asset, m_AutoSyncTransforms: 0), so a
            // collider created or re-cooked from script is NOT queryable until a
            // sync happens. Physics otherwise only catches up inside FixedUpdate —
            // and a raycast issued from Update before that never sees it.
            //
            // Without this the floor presented as a perfect collider that answered
            // nothing: cooking=30, sharedMesh with 20 verts / 10 tris, convex=false,
            // enabled, layer 7, bounds 60x60 — and an unmasked ray straight down
            // through it hit nothing at all.
            //
            // RoomSaveManager already does exactly this after spawning blocks, for
            // the same reason, and is the only other caller in the project. That is
            // why walls seat correctly and this floor did not.
            Physics.SyncTransforms();

            SurfaceChanged?.Invoke(this);
        }

        // --- Wireframe overlay ---------------------------------------------------

        private FloorWireOverlay _wire;

        /// <summary>
        /// The editing guides: the real triangulation drawn as lines over the
        /// surface. Created on demand so a level authored in the editor gets one
        /// without any scene wiring.
        /// </summary>
        public FloorWireOverlay Wire
        {
            get
            {
                if (_wire == null)
                {
                    _wire = GetComponent<FloorWireOverlay>();
                    if (_wire == null) _wire = gameObject.AddComponent<FloorWireOverlay>();
                }
                return _wire;
            }
        }

        /// <summary>Get the overlay only if one already exists, without creating it.
        /// Used to hide a wire on a level that may never need one.</summary>
        public bool TryGetWire(out FloorWireOverlay wire)
        {
            if (_wire == null) _wire = GetComponent<FloorWireOverlay>();
            wire = _wire;
            return wire != null;
        }

        /// <summary>
        /// Refresh the wireframe, but ONLY WHEN IT IS ACTUALLY VISIBLE.
        ///
        /// This is the single most important line in the floor's frame budget. The
        /// overlay is shown for one storey and only inside the floor mode, so
        /// outside it every rebuild is pure waste — and during normal play a brush
        /// is not even running. Gating here means the whole wireframe costs exactly
        /// nothing until the player opens the mode.
        ///
        /// Note the overlay is NOT created just to ask: touching the Wire property
        /// would spawn the child object and its material on a level that may never
        /// show one.
        /// </summary>
        private void RebuildWire()
        {
            if (Data == null) return;
            if (_wire == null)
            {
                _wire = GetComponent<FloorWireOverlay>();
                if (_wire == null) return;   // never shown, never built
            }
            if (!_wire.IsVisible) return;

            _wire.Rebuild(Data, Data.TopologyVersion);
        }

        /// <summary>
        /// Surface height at an XZ position IN THIS LEVEL'S SPACE, or false where
        /// there is no visible floor — off the level, or over a cut-out.
        ///
        /// A hole's triangles are still in the mesh at the height the floor had when
        /// it was cut, so sampling them reported that stale height as "the floor
        /// here". The add tool then put restored floor there instead of where the
        /// player was pointing.
        /// </summary>
        public bool TrySampleHeight(float x, float z, out float y)
        {
            y = _baseHeight;
            if (Data == null) return false;

            int t = PointLocation.Locate(Data, x, z, -1);
            if (t == PointLocation.Outside || !Data.IsLive(t)) return false;

            y = PointLocation.HeightIn(Data, t, x, z);
            return true;
        }
    }
}
