// ShapeMesh.cs
// Gives a placed box its real shape — table or cylinder — by generating the mesh of
// its child "Cube" (ShapeMeshBuilder), and re-generating it whenever the box is resized.
// The root keeps being a plain scaled box, so everything that works on boxes (resize
// arrows, save scale, undo, groups, the bounding BoxCollider) keeps working unchanged.
//
// ⚠ THE SAME RULE AS WallOpenings: never touch MeshFilter.mesh, only .sharedMesh. The
// prefab's mesh is Unity's shared built-in cube; .mesh would clone it per object behind
// our back, and writing into the shared one would reshape every block in the game.
//
// Added at runtime (builders on placement, RoomSaveManager on load), never authored on
// a prefab — so the shape is decided by the BlockDefinition, not by scene data.
//
// THE COLLIDER FOLLOWS THE SHAPE. A placed table or cylinder must not keep the prefab's
// box: you could not reach under a table or between its legs, and rays aimed past a
// cylinder's side stopped on its invisible corners. So a placed shape disables its
// BoxCollider and drives a non-convex MeshCollider from the generated mesh — the
// WallColliderBuilder pattern. The build PREVIEW gets no collider at all (Make's
// `collider` flag), or it would catch the very ray that is placing it.
//
// Two traps from earlier runtime colliders, both handled in RefreshCollider:
//   - AddComponent leaves includeLayers/excludeLayers at 0xFFFFFFFF, so every query
//     silently misses it — the filters are reset explicitly;
//   - Auto Sync Transforms is off, so a freshly cooked collider is invisible to rays
//     until Physics.SyncTransforms().

using UnityEngine;

namespace VRMP.Build.Shapes
{
    public class ShapeMesh : MonoBehaviour
    {
        [SerializeField] private BlockShape _shape = BlockShape.Box;

        [Tooltip("Shape parameter in metres: pedestal leg diameter, or four-leg inset. " +
                 "<= 0 on a pedestal = proportional default.")]
        [SerializeField] private float _param;

        [Tooltip("Drive a MeshCollider from the generated mesh (placed objects). Off for " +
                 "the build preview, which must never be hit by a ray.")]
        [SerializeField] private bool _drivesCollider;

        public BlockShape Shape => _shape;
        public float Param => _param;

        private MeshFilter _target;
        private Mesh _generated;
        private Bounds _bounds;
        private bool _init;
        private Vector3 _lastScale;

        /// <summary>
        /// Give <paramref name="go"/> this shape (adds the component if needed). The
        /// builder and the loader both come through here, so they build the same thing.
        /// </summary>
        /// <param name="collider">True for placed objects: the collider is rebuilt to
        /// match the shape. False for the build preview.</param>
        public static ShapeMesh Make(GameObject go, BlockShape shape, float param, bool collider = false)
        {
            if (go == null || shape == BlockShape.Box) return null;
            var sm = go.GetComponent<ShapeMesh>();
            if (sm == null) sm = go.AddComponent<ShapeMesh>();
            sm._drivesCollider = collider;
            sm.Configure(shape, param);
            if (collider) sm.RefreshCollider();   // Configure may have skipped the rebuild
            return sm;
        }

        /// <summary>Set shape and parameter; rebuilds only if either changed.</summary>
        public void Configure(BlockShape shape, float param)
        {
            EnsureInitialized();
            if (_generated != null && shape == _shape && Mathf.Approximately(param, _param)) return;
            _shape = shape;
            _param = param;
            Rebuild();
        }

        public void SetParam(float param) => Configure(_shape, param);

        /// <summary>Rebuild now if the scale moved since the last build. Lets a caller
        /// that has just rescaled the object (the build preview) avoid a one-frame lag
        /// behind Update.</summary>
        public void Refresh()
        {
            EnsureInitialized();
            if (_generated == null || (transform.localScale - _lastScale).sqrMagnitude > 1e-10f)
                Rebuild();
        }

        private void Awake()
        {
            EnsureInitialized();

            // A collider from an earlier session/scene save would keep whatever filters it
            // was created with; normalise them on load, not only when rebuilding.
            if (_target != null && _target.TryGetComponent<MeshCollider>(out var mc))
            {
                mc.includeLayers = 0;
                mc.excludeLayers = 0;
            }
        }

        // Resize arrows and group scaling write localScale directly and know nothing about
        // shapes; legs are metric, so a new scale needs new geometry.
        private void Update()
        {
            if (_shape == BlockShape.Box) return;
            if ((transform.localScale - _lastScale).sqrMagnitude < 1e-10f) return;
            Rebuild();
        }

        private void OnDestroy()
        {
            // Generated meshes are not garbage collected. (Edit mode — tests, editor
            // tools — refuses Destroy.)
            if (_generated == null) return;
            if (Application.isPlaying) Destroy(_generated);
            else DestroyImmediate(_generated);
        }

        private void EnsureInitialized()
        {
            if (_init) return;
            _init = true;

            foreach (var mf in GetComponentsInChildren<MeshFilter>())
            {
                if (mf.sharedMesh == null) continue;
                if (VRMP.Build.Openings.OpeningDecoration.IsDecoration(mf)) continue;
                _target = mf;
                break;
            }
            if (_target == null)
            {
                Debug.LogWarning($"[VRMP] ShapeMesh on '{name}': no MeshFilter found, disabled.");
                enabled = false;
                return;
            }

            // Captured ONCE from the untouched mesh, in the mesh's own space: the shape
            // fills exactly the box the prefab's cube filled.
            _bounds = _target.sharedMesh.bounds;
        }

        private void Rebuild()
        {
            EnsureInitialized();
            if (_target == null || _shape == BlockShape.Box) return;

            _lastScale = transform.localScale;

            if (_generated == null)
            {
                _generated = new Mesh { name = $"ShapeMesh_{GetInstanceID()}" };
                _generated.MarkDynamic(); // rebuilt on every resize
            }

            // Mesh-space units -> metres: the mesh child's scale relative to the root,
            // times the root's own. Identity child (the usual prefab) = localScale.
            Vector3 scale = Vector3.Scale(transform.localScale, ChildScale());
            ShapeMeshBuilder.Build(_generated, _shape, _bounds, scale, _param);
            _target.sharedMesh = _generated;

            RefreshCollider();
        }

        /// <summary>
        /// Placed objects only: swap the prefab's box for a MeshCollider of the generated
        /// mesh, re-cooked after every rebuild. The box is disabled, not destroyed — the
        /// same choice WallColliderBuilder makes, and Draggable requires a Collider on
        /// the root.
        /// </summary>
        private void RefreshCollider()
        {
            if (!_drivesCollider || _target == null || _generated == null) return;

            foreach (var box in GetComponentsInChildren<BoxCollider>(true))
            {
                if (box == null || VRMP.Build.Openings.OpeningDecoration.IsDecoration(box)) continue;
                if (box.enabled) box.enabled = false;
            }

            // Beside the mesh it describes, so it is posed by the same transform.
            var host = _target.gameObject;
            if (!host.TryGetComponent<MeshCollider>(out var mc)) mc = host.AddComponent<MeshCollider>();

            mc.includeLayers = 0;
            mc.excludeLayers = 0;

            // A table is not a convex hull — that would fill the space under it back in.
            mc.convex = false;

            // Reassign even when it is the same Mesh: MeshCollider keeps its cooked data
            // until sharedMesh is set again, and Rebuild writes into the same instance.
            mc.sharedMesh = null;
            mc.sharedMesh = _generated;

            Physics.SyncTransforms();
        }

        private Vector3 ChildScale()
        {
            if (_target.transform == transform) return Vector3.one;
            Vector3 s = Vector3.one;
            for (var t = _target.transform; t != null && t != transform; t = t.parent)
                s = Vector3.Scale(s, t.localScale);
            return s;
        }
    }
}
