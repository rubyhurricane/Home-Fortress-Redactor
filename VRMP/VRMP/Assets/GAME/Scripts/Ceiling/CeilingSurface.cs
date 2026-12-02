// CeilingSurface.cs
// ONE ceiling panel: a ring of CeilingAnchors, the Mesh built from them, and the
// MeshCollider the rest of the game raycasts against. Modelled on FloorLevel, minus the
// triangulation — see CeilingMeshBuilder for how a ring of a dozen points is covered.
//
// THE TRANSFORM STAYS AT IDENTITY, all geometry in the vertices. This is not tidiness: a
// ceiling MOVES IN RESPONSE TO WALLS MOVING, which is precisely the shape of the reactive
// transform loop that has caused native stack overflows on-device. A surface that wrote
// its own transform in response to a wall could be read by something that then moved the
// wall, and per-system guards cannot see a cycle that closes BETWEEN systems. Keeping the
// transform inert removes the whole class of failure by construction — the same decision
// FloorLevel documents.
//
// ⚠ Only ever assign MeshFilter.sharedMesh, never .mesh. Writing .mesh clones whatever it
// points at, once per assignment — here that would be once per frame that a wall moves.
//
// FOLLOWING IS POLLED, NOT SUBSCRIBED. There is no event when a wall moves: walls are
// dragged, stretched by the joint solver, resized by an arrow, and raised by ChangeHeight,
// and only some of those pass through anything a ceiling could hook. So the surface
// compares its resolved points against the last ones each frame and rebuilds when they
// differ (AnchorsMoved). That costs a handful of TransformPoints per surface per frame.
//
// COLLIDER COOKING IS THE EXPENSIVE PART (8-40 ms against an 11-14 ms budget). It is
// deferred while anything is moving and cooked once things settle — never per frame.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;

namespace VRMP.Ceiling
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(MeshFilter))]
    [RequireComponent(typeof(MeshRenderer))]
    public class CeilingSurface : MonoBehaviour
    {
        [Tooltip("Stable identity, so a save can name this surface. Assigned by CeilingSystem.")]
        [SerializeField] private int _surfaceUid;

        [Tooltip("The ring of vertices, in contour order. Each hangs from a wall top point.")]
        [SerializeField] private List<CeilingAnchor> _anchors = new();

        public int SurfaceUid { get => _surfaceUid; set => _surfaceUid = value; }

        public IReadOnlyList<CeilingAnchor> Anchors => _anchors;
        public int VertexCount => _anchors.Count;

        public Mesh GeneratedMesh => _generated;

        /// <summary>
        /// The plan the current mesh was built from — outline order and triangles. Read by
        /// CeilingSurfaceWire, which draws exactly these edges rather than re-planning.
        /// Empty when the ring encloses nothing.
        /// </summary>
        public CeilingLayout Layout => _layout;

        /// <summary>Goes up on every rebuild, so a reader can tell the layout changed.</summary>
        public int LayoutRevision { get; private set; }

        private readonly CeilingLayout _layout = new();

        private Mesh _generated;

        // A SEPARATE, DOUBLE-SIDED mesh for the collider. A non-convex MeshCollider is
        // one-sided to queries and this project has m_QueriesHitBackfaces = 0, so a
        // down-facing ceiling is invisible to a ray coming from below it — i.e. from the
        // player. See CeilingMeshBuilder.BuildDoubleSided.
        private Mesh _colliderMesh;

        private MeshFilter _filter;
        private MeshCollider _collider;

        // The world points the current mesh was built from, so movement can be detected
        // without rebuilding to find out.
        private readonly List<Vector3> _resolved = new();

        // The same points in THIS PANEL'S OWN SPACE — what the mesh is built from.
        //
        // The anchors resolve to WORLD positions (wall tops), and the panel sits under the
        // world pivot. The two coincide only while the pivot is at identity, and
        // RoomPositioner rotates and moves the pivot — which every player in MR does to
        // line the room up with their real one. Building from world points then applied
        // the pivot's transform a SECOND time: the panel came out turned and shifted
        // against its own walls (3.4 m off for a 3 m / 40° move), while the preview, drawn
        // in world space, showed the right shape. Reported as "the ceiling builds a
        // completely different shape from the preview"; the collider went with it, so
        // selection and the air grid hit a ceiling that was not where it was drawn.
        // See Tests/Editor/CeilingPivotTests.
        private readonly List<Vector3> _local = new();
        private bool _colliderDirty;

        private void Awake()
        {
            _filter = GetComponent<MeshFilter>();
            _collider = GetComponent<MeshCollider>();

            // Repair the collider's layer filters even on a surface that merely loaded
            // with the scene — the broken values a runtime AddComponent produces get
            // baked into the scene file, and would otherwise persist for the session.
            NormaliseColliderFilters();
        }

        private void OnDestroy()
        {
            // Both meshes are ours: we allocated them, and nothing else points at them.
            if (_generated != null) Destroy(_generated);
            if (_colliderMesh != null) Destroy(_colliderMesh);
        }

        // --- Contour ---------------------------------------------------------------

        /// <summary>Replace the whole ring and rebuild. Used on creation and on load.</summary>
        public void SetContour(List<CeilingAnchor> anchors)
        {
            _anchors.Clear();
            if (anchors != null) _anchors.AddRange(anchors);
            Rebuild(withCollider: true);
        }

        /// <summary>The player's edit for one vertex (v1 moves Y only).</summary>
        public void SetVertexOffset(int index, Vector3 offset)
        {
            if (index < 0 || index >= _anchors.Count) return;

            var a = _anchors[index];
            a.offset = offset;
            _anchors[index] = a;
        }

        public Vector3 GetVertexOffset(int index) =>
            index >= 0 && index < _anchors.Count ? _anchors[index].offset : Vector3.zero;

        // --- Highlight ---------------------------------------------------------------
        //
        // The same three states and the same priority as Modes.Selectable: Selected >
        // Hovered > Normal.
        //
        // A panel ALSO carries a real Selectable (added by CeilingSystem) so that Main
        // mode can hover, select and delete it like any other object. This state is kept
        // anyway because ceiling mode drives the highlight itself — from markers and vertex
        // drags, which SelectionController knows nothing about — and the two are kept in
        // step by forwarding into the Selectable rather than by painting the renderer
        // twice. See ApplyState.

        public enum HighlightState { Normal, Hovered, Selected }

        /// <summary>
        /// The panel's highlight state.
        ///
        /// Read THROUGH the Selectable when there is one, rather than from the local
        /// flags. SelectionController calls Selectable.Deselect() directly — on a new
        /// pick, on ClearSelection, on delete — and knows nothing about this component, so
        /// a locally cached copy would go stale the first time Main mode changed the
        /// selection, and report Selected for a panel that plainly is not.
        /// </summary>
        public HighlightState State
        {
            get
            {
                var sel = GetComponent<VRMP.Modes.Selectable>();
                if (sel == null) return _state;

                return sel.IsSelected ? HighlightState.Selected
                     : sel.IsHovered  ? HighlightState.Hovered
                     :                  HighlightState.Normal;
            }
        }

        private HighlightState _state = HighlightState.Normal;

        private Material _normal, _hovered, _selected;
        private bool _isHovered, _isSelected;

        /// <summary>Hand this panel its three materials. Called by CeilingSystem.</summary>
        public void SetMaterials(Material normal, Material hovered, Material selected)
        {
            _normal = normal;
            _hovered = hovered;
            _selected = selected;
            ApplyState();
        }

        public void SetHovered(bool hovered)
        {
            if (_isHovered == hovered) return;
            _isHovered = hovered;

            // Forwarded so ceiling mode and Main mode drive the SAME highlight rather than
            // two that overwrite each other — see ApplyState.
            var sel = GetComponent<VRMP.Modes.Selectable>();
            if (sel != null) sel.SetHovered(hovered);

            RefreshState();
        }

        public void SetSelected(bool selected)
        {
            if (_isSelected == selected) return;
            _isSelected = selected;

            var sel = GetComponent<VRMP.Modes.Selectable>();
            if (sel != null)
            {
                if (selected) sel.Select(); else sel.Deselect();
            }

            RefreshState();
        }

        private void RefreshState()
        {
            HighlightState next =
                _isSelected ? HighlightState.Selected :
                _isHovered  ? HighlightState.Hovered  :
                              HighlightState.Normal;

            if (next == _state) return;
            _state = next;
            ApplyState();
        }

        private void ApplyState()
        {
            // ONE WRITER FOR THE MATERIAL.
            //
            // A panel also carries a Modes.Selectable, so Main mode can hover and select it
            // like any other object — and that paints the SAME renderer from the SAME three
            // materials. Two writers on one slot means whichever ran last wins, which shows
            // up as a highlight that sticks after the ray leaves, or one that never appears.
            //
            // Selectable owns it whenever it is there: it is the project-wide convention
            // and it is what Main mode drives. In ceiling mode this class simply forwards
            // its state into that same Selectable (see SetHovered/SetSelected), so the two
            // cannot disagree.
            var sel = GetComponent<VRMP.Modes.Selectable>();
            if (sel != null) return;

            var mr = GetComponent<MeshRenderer>();
            if (mr == null) return;

            Material mat = _state switch
            {
                HighlightState.Selected => _selected,
                HighlightState.Hovered  => _hovered,
                _                       => _normal,
            };

            // sharedMaterial, not .material: a panel has exactly one slot and these are
            // shared assets, so assigning .material would instantiate (and leak) a copy
            // per panel and break batching. Selectable uses .materials only because it
            // must preserve extra slots it does not own; there are none here.
            if (mat != null && mr.sharedMaterial != mat) mr.sharedMaterial = mat;
        }

        /// <summary>World position of one vertex, as last resolved.</summary>
        public bool TryGetVertexWorld(int index, out Vector3 world)
        {
            world = Vector3.zero;
            if (index < 0 || index >= _resolved.Count) return false;
            world = _resolved[index];
            return true;
        }

        // --- Following the walls ----------------------------------------------------

        /// <summary>
        /// Resolve every anchor, remembering the result. Returns true when any point
        /// moved since the last call — i.e. the mesh is now stale.
        /// </summary>
        public bool AnchorsMoved()
        {
            const float MoveEps = 1e-5f;   // ~0.01 mm, well under any real motion

            bool moved = _local.Count != _anchors.Count;

            // World -> this panel's own space, which is where the mesh lives. See _local.
            var tr = transform;

            for (int i = 0; i < _anchors.Count; i++)
            {
                var a = _anchors[i];
                a.TryResolve(out Vector3 w);

                // Remember the resolved position ON THE ANCHOR, so a wall that later
                // disappears leaves the vertex where it last legitimately was rather
                // than at whatever it was authored with.
                if (a.IsBound)
                {
                    a.lastWorld = w - a.offset;
                    _anchors[i] = a;
                }

                Vector3 l = tr.InverseTransformPoint(w);

                if (i >= _local.Count) { _local.Add(l); _resolved.Add(w); moved = true; continue; }

                // MOVED MEANS MOVED RELATIVE TO THE PANEL. When the whole room is
                // repositioned the walls and this panel move together: every world point
                // changes, the local ones do not, and the mesh — riding along as a child —
                // is already right. Comparing world points here rebuilt every panel on
                // every frame of a room move, for an identical mesh.
                if ((_local[i] - l).sqrMagnitude > MoveEps * MoveEps) moved = true;
                _local[i] = l;
                _resolved[i] = w;
            }

            while (_local.Count > _anchors.Count) _local.RemoveAt(_local.Count - 1);
            while (_resolved.Count > _anchors.Count) _resolved.RemoveAt(_resolved.Count - 1);

            return moved;
        }

        // --- Mesh -------------------------------------------------------------------

        /// <summary>
        /// Regenerate the mesh from the anchors.
        ///
        /// Pass withCollider: false while something is still moving and true once it
        /// settles — cooking dominates the frame otherwise.
        /// </summary>
        public void Rebuild(bool withCollider)
        {
            using var guard = RecursionGuard.Enter("CeilingSurface.Rebuild");
            if (guard.TooDeep) return;

            AnchorsMoved();   // fills _resolved and _local

            if (_filter == null) _filter = GetComponent<MeshFilter>();

            if (_generated == null)
            {
                _generated = new Mesh { name = $"Ceiling {_surfaceUid}" };
                _generated.MarkDynamic();
            }

            // LOCAL points, never _resolved: see _local for the bug this was.
            bool built = CeilingMeshBuilder.Build(_generated, _local, _layout);
            LayoutRevision++;

            _filter.sharedMesh = _generated;

            if (built) EnableOutlineOnce();

            if (!built)
            {
                // A ring that encloses nothing. The mesh is cleared, so drop the
                // collider's copy too rather than leaving the last good shape
                // standing invisibly in the physics scene.
                if (_collider != null) _collider.sharedMesh = null;
                if (_colliderMesh != null) _colliderMesh.Clear();
                return;
            }

            if (withCollider) RefreshCollider();
            else _colliderDirty = true;
        }

        private bool _outlineReady;

        /// <summary>
        /// Switch the selection outline's edges on once the panel has a mesh.
        ///
        /// Selectable puts the edges material on as soon as it is added, but its per-
        /// renderer half (SelectionOutline.ApplyBlock) only sets _EdgeEnabled = 1 when the
        /// renderer HAS a mesh — and a drawn panel gets its Selectable before its first
        /// mesh (CeilingSystem.CreateSurfaceObject, then SetContour). Left alone, a new
        /// ceiling would show no outline until the first hover changed its state.
        ///
        /// Once is enough: the shader's triangle mode reads the edges from the vertices,
        /// so nothing in the block goes stale when the mesh is rebuilt.
        /// </summary>
        private void EnableOutlineOnce()
        {
            if (_outlineReady) return;

            var mr = GetComponent<MeshRenderer>();
            if (mr == null || !VRMP.Modes.SelectionOutline.IsOutlineMaterial(mr.sharedMaterial)) return;

            VRMP.Modes.SelectionOutline.ApplyBlock(mr, true);
            _outlineReady = true;
        }

        /// <summary>Cook the collider if a cheap rebuild left it behind.</summary>
        public void FlushCollider()
        {
            if (!_colliderDirty) return;
            _colliderDirty = false;
            RefreshCollider();
        }

        public void RefreshCollider()
        {
            if (_generated == null) return;

            if (_collider == null)
            {
                _collider = GetComponent<MeshCollider>();
                if (_collider == null) _collider = gameObject.AddComponent<MeshCollider>();
            }

            NormaliseColliderFilters();

            // The full default set, assigned rather than left alone. FloorLevel records
            // the failure that made this explicit: stripping the flags to UseFastMidphase
            // produced a collider with correct bounds, enabled, on the right layer, that
            // answered NO query at all.
            _collider.cookingOptions = MeshColliderCookingOptions.EnableMeshCleaning
                                     | MeshColliderCookingOptions.WeldColocatedVertices
                                     | MeshColliderCookingOptions.CookForFasterSimulation
                                     | MeshColliderCookingOptions.UseFastMidphase;

            _collider.convex = false;

            // Cook the DOUBLE-SIDED copy, not the render mesh — a one-sided collider
            // would let the hand ray pass straight through a ceiling seen from below.
            if (_colliderMesh == null)
                _colliderMesh = new Mesh { name = $"Ceiling {_surfaceUid} (collider)" };

            CeilingMeshBuilder.BuildDoubleSided(_colliderMesh, _generated);

            // MANDATORY: MeshCollider caches the cooked data, and re-assigning the same
            // mesh reference is a no-op without this (the WallColliderBuilder lesson).
            _collider.sharedMesh = null;
            _collider.sharedMesh = _colliderMesh;

            // Auto Sync Transforms is OFF project-wide, so a collider cooked from script
            // is not queryable until a sync — and physics otherwise only catches up in
            // FixedUpdate, which a raycast issued from Update never waits for.
            Physics.SyncTransforms();

            _colliderDirty = false;
        }

        /// <summary>
        /// A MeshCollider added at runtime comes up with includeLayers AND excludeLayers
        /// set to 0xFFFFFFFF. Exclude wins, so it silently answers nothing while
        /// rendering perfectly — the single most baffling failure this project has hit.
        /// </summary>
        private void NormaliseColliderFilters()
        {
            if (_collider == null) return;
            _collider.includeLayers = 0;
            _collider.excludeLayers = 0;
        }
    }
}
