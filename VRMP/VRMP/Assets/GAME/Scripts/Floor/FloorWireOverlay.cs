// FloorWireOverlay.cs
// The wireframe overlay for one FloorLevel: a child object carrying a line mesh
// of the level's real triangulation.
//
// A CHILD OBJECT, NOT A SECOND MATERIAL ON THE LEVEL.
// A second submesh on the level's own MeshFilter would have to share its index
// buffer and topology — and the wire is Lines while the surface is Triangles, so
// they cannot live in one mesh. A child also means the overlay can be disabled
// outright when the mode closes, which costs nothing at all, rather than drawing
// a fully transparent pass over the whole floor every frame.
//
// IT CREATES ITSELF. FloorLevel adds this component and this component builds its
// own child, renderer and material. Nothing about the wireframe needs to be wired
// in the editor — matching FloorBrushHighlight's reasoning: a guide that silently
// fails to appear because a reference was left empty is indistinguishable from a
// broken shader, and this feature has already cost several build cycles to
// exactly that class of invisible failure.
//
// REBUILT ON TOPOLOGY CHANGE ONLY, plus position refreshes during a stroke.
// A brush stroke moves vertices without changing topology, so the edge list is
// unchanged and only the coordinates move — but a line mesh has no cheap
// positions-only path the way the surface does (its vertices are not shared, and
// the vertex crosses are generated, not copied). The whole rebuild is ~0.2 ms for
// a 1 m grid, so it simply rebuilds; the cost that mattered was collider cooking,
// and this touches no collider.

using UnityEngine;
using VRMP.Floor.Geometry;

namespace VRMP.Floor
{
    [DisallowMultipleComponent]
    public class FloorWireOverlay : MonoBehaviour
    {
        [Tooltip("Metres the wire is raised above the surface so it does not " +
                 "z-fight. Small: too much and the grid visibly floats off a " +
                 "stair riser.")]
        [SerializeField] private float _lift = 0.004f;

        [Tooltip("Half-length of the cross drawn at each vertex, in metres. Mobile " +
                 "GL ES / Vulkan has no dependable point primitive, so a vertex is " +
                 "two short crossed arms. Their WIDTH is in the VRMP/FloorWire " +
                 "shader, in pixels. Set 0 to draw edges only, which removes most " +
                 "of the overlay's vertices.")]
        [SerializeField] private float _dotSize = 0.035f;

        [Tooltip("Skip the vertex dots once the mesh has more vertices than this. " +
                 "The dots cost eight vertices each, so on a dense floor they " +
                 "are most of the overlay — and at that density they are visual " +
                 "noise anyway, because the grid squares are smaller than the dots. " +
                 "0 disables the limit.")]
        [SerializeField] private int _dotVertexLimit = 6000;

        private Mesh _mesh;
        private MeshFilter _filter;
        private MeshRenderer _renderer;
        private GameObject _child;

        private int _builtTopology = -1;
        private bool _everBuilt;

        private static Material _sharedMaterial;

        /// <summary>Whether the overlay is currently drawing. FloorLevel reads this
        /// to skip rebuilding a wireframe nobody can see.</summary>
        public bool IsVisible => _renderer != null && _renderer.enabled;

        /// <summary>
        /// Show or hide the whole overlay. Disabling the renderer is free; drawing a
        /// transparent wireframe over the entire floor is not.
        ///
        /// Showing it also forces a rebuild, because while hidden the overlay skips
        /// every refresh — so its mesh is however the floor looked when the mode was
        /// last closed. Without this, opening the mode after sculpting would show
        /// the wire tracing the OLD surface.
        /// </summary>
        public void SetVisible(bool visible)
        {
            if (visible && _renderer == null) EnsureChild();
            if (_renderer == null) return;

            bool was = _renderer.enabled;
            _renderer.enabled = visible;

            if (visible && !was) _needsRebuild = true;
        }

        /// <summary>True when the overlay was hidden through an edit and must catch
        /// up before it is trusted on screen.</summary>
        private bool _needsRebuild;

        /// <summary>Bring the mesh up to date if it was hidden while the floor
        /// changed. Called by the driver once the overlay is visible again.</summary>
        public void RefreshIfStale(FloorMeshData data, int topologyVersion)
        {
            if (!_needsRebuild || !IsVisible) return;
            _needsRebuild = false;
            Rebuild(data, topologyVersion);
        }

        /// <summary>Fade the wire without toggling it, so entering the mode ramps in
        /// rather than popping. Driven by FloorBrushHighlight.
        ///
        /// <paramref name="nonSelected"/> draws it in the shader's dark-violet,
        /// reduced-strength look for a storey other than the one being edited, with
        /// the brush highlight switched off. Both go through the per-renderer block:
        /// every overlay shares one material.</summary>
        public void SetStrength(float strength, bool nonSelected = false)
        {
            if (_renderer == null) return;

            _mpb ??= new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(_mpb);
            _mpb.SetFloat(StrengthId, Mathf.Clamp01(strength));
            _mpb.SetFloat(InactiveId, nonSelected ? 1f : 0f);
            _mpb.SetFloat(RefuseId, RefuseAmount());
            _renderer.SetPropertyBlock(_mpb);
        }

        /// <summary>
        /// Flash this grid orange for a moment: a button was pressed, but what it asked
        /// for could not be done here (a storey over existing floor, removing the base
        /// floor). Without it the press looks simply ignored.
        ///
        /// Played out by SetStrength, which FloorBrushHighlight calls every frame while
        /// the mode is open — so there is no coroutine and nothing to stop.
        /// </summary>
        public void FlashRefused()
        {
            _refusedAt = Time.unscaledTime;
            if (_renderer == null) EnsureChild();

            // Heard as well as seen: the refused floor may be out of view. At the head,
            // since the grid has no single spot the refusal belongs to.
            var cam = Camera.main;
            VRMP.Build.Fx.ActionSfx.Invalid(cam != null ? cam.transform.position : transform.position);
        }

        // Full strength for the hold, then fades out.
        private const float RefuseHold = 0.15f;
        private const float RefuseFade = 0.35f;
        private float _refusedAt = -99f;

        private float RefuseAmount()
        {
            float t = Time.unscaledTime - _refusedAt;
            if (t < RefuseHold) return 1f;
            return Mathf.Clamp01(1f - (t - RefuseHold) / RefuseFade);
        }

        private MaterialPropertyBlock _mpb;
        private static readonly int StrengthId = Shader.PropertyToID("_WireStrength");
        private static readonly int InactiveId = Shader.PropertyToID("_Inactive");
        private static readonly int RefuseId = Shader.PropertyToID("_Refuse");

        /// <summary>
        /// Regenerate the wire from <paramref name="data"/>.
        ///
        /// The expensive half — working out which edges exist — runs only when
        /// <paramref name="topologyVersion"/> has moved. A brush stroke moves
        /// vertices without changing the edge list, so it takes the cheap path and
        /// only rewrites coordinates. Measured on a 1 m grid over 60x60: 1.0 ms for
        /// the topology, 0.28 ms for a position refresh. Doing both every frame,
        /// as the first version did, cost 19.3 ms — more than a whole frame.
        /// </summary>
        public void Rebuild(FloorMeshData data, int topologyVersion)
        {
            if (data == null) return;

            EnsureChild();

            bool freshMesh = false;
            if (_mesh == null)
            {
                _mesh = new Mesh { name = "FloorWire" };
                _mesh.MarkDynamic();
                freshMesh = true;
            }

            // Hidden overlays still get their topology recomputed, because the cache
            // is STATIC and shared by every level: skipping the rebuild here would
            // leave the next level to render using this one's edge list.
            if (freshMesh || !_everBuilt || topologyVersion != _builtTopology)
            {
                FloorWireBuilder.BuildTopology(data);
                _builtTopology = topologyVersion;
                _everBuilt = true;
            }
            else
            {
                // Another level may have overwritten the shared cache since this one
                // last drew. Rebuilding it is the correct answer; see the note on
                // _cacheOwner below for why that is usually free.
                if (_cacheOwner != this) FloorWireBuilder.BuildTopology(data);
            }

            if (_cacheOwner != this)
            {
                FloorWireBuilder.InvalidateLayout();
                _cacheOwner = this;
            }

            // On a dense floor the dots stop being useful before they stop being
            // expensive: eight vertices each, against two for an edge, at a
            // spacing where the dot is wider than the cell it marks.
            float dots = _dotSize;
            if (_dotVertexLimit > 0 && data.VertexCount > _dotVertexLimit) dots = 0f;

            FloorWireBuilder.RefreshPositions(_mesh, data, _lift, dots);

            if (_filter != null) _filter.sharedMesh = _mesh;
        }

        // WHICH LEVEL THE SHARED TOPOLOGY CACHE CURRENTLY HOLDS.
        //
        // FloorWireBuilder's cache is static — one edge list, not one per level.
        // Every storey now shows a wire in the floor mode (the non-selected ones in
        // violet), but each overlay keeps its OWN finished mesh; the cache is only
        // scratch for building one. Only the storey being edited rebuilds every
        // frame, so the cache stays with it and switching owner — a full topology
        // pass — happens just when some other storey changes (moved by the two-
        // handed grab, or shown again). This field makes the sharing explicit: if a
        // different level builds, the cache is rebuilt for it rather than reused.
        private static FloorWireOverlay _cacheOwner;

        private void EnsureChild()
        {
            if (_child != null) return;

            _child = new GameObject("[Wire]");
            _child.transform.SetParent(transform, false);

            // The level's transform is identity and all height lives in the mesh,
            // so the child is identity too. Anything else would double-offset.
            _child.transform.localPosition = Vector3.zero;
            _child.transform.localRotation = Quaternion.identity;
            _child.transform.localScale = Vector3.one;

            // NO COLLIDER, and the layer is deliberately NOT the floor layer.
            // A child on layer 7 would be picked up by the tool's own raycast and
            // by DraggableWall's downward probe — the "runtime-spawned children
            // break raycasts" trap this project has been bitten by before. The
            // overlay must be invisible to every physics query.
            _child.layer = gameObject.layer == 7 ? 0 : gameObject.layer;

            _filter = _child.AddComponent<MeshFilter>();
            _renderer = _child.AddComponent<MeshRenderer>();

            // The same material in both slots: submesh 0 is the edges (Lines),
            // submesh 1 the vertex crosses (Triangles). See FloorWireBuilder.
            var mat = GetSharedMaterial();
            _renderer.sharedMaterials = new[] { mat, mat };

            // After the surface, before the menus (sorting order 0). The shader is in
            // the same Transparent queue as both, so this order is what decides —
            // it used to be Overlay, and drew straight over every menu panel.
            _renderer.sortingOrder = FloorLevel.SurfaceSortingOrder + 1;
            _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            _renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            _renderer.enabled = false;   // shown only while the mode is open
        }

        /// <summary>
        /// One material for every level and every session. Created from the shader
        /// rather than referenced as an asset so there is no inspector field to
        /// leave empty — the failure mode this whole component is arranged to avoid.
        /// </summary>
        private static Material GetSharedMaterial()
        {
            if (_sharedMaterial != null) return _sharedMaterial;

            // NOTHING IN A SCENE REFERENCES THIS SHADER, so a player build strips it
            // unless it is listed in Project Settings > Graphics > Always Included
            // Shaders. In the Editor Shader.Find searches the whole project and
            // succeeds regardless — which is exactly how this kind of bug reaches a
            // headset: it works every time you test it and is missing in the build.
            //
            // Hence the loud error rather than a silent null material: a wireframe
            // that simply fails to appear is indistinguishable from one that is
            // switched off, and this feature has already cost several build cycles
            // to that class of invisible failure.
            var sh = Shader.Find("VRMP/FloorWire");
            if (sh == null)
            {
                Debug.LogError("[FloorWireOverlay] Shader 'VRMP/FloorWire' not found. " +
                               "Add it to Project Settings > Graphics > Always Included " +
                               "Shaders — nothing in a scene references it, so the build " +
                               "strips it. The wireframe will be missing until then.");
                return null;
            }

            _sharedMaterial = new Material(sh) { name = "FloorWire (runtime)" };
            _sharedMaterial.hideFlags = HideFlags.HideAndDontSave;
            return _sharedMaterial;
        }

        private void OnDestroy()
        {
            // Generated meshes are not garbage collected; one per level per session
            // is a slow bleed on a Quest.
            if (_mesh != null) Destroy(_mesh);
        }
    }
}
