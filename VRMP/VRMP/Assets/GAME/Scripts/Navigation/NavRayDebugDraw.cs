// NavRayDebugDraw.cs
// Shows the rays the navigation system is casting right now, as coloured line segments.
//
// A RING BUFFER OF THE LAST FEW, NOT ALL OF THEM.
// The fill casts on the order of a thousand rays a frame and the brush a hundred. Drawing
// them all would be a solid wall of lines that says nothing, and would cost more than the
// raycasting it is meant to illustrate. A short window of the most recent ones reads as
// "the brush is working over there", which is the actual question.
//
// IT CREATES ITSELF, like FloorWireOverlay and the rest of this project's overlays: mesh,
// renderer and material are built in code. A guide that fails to appear because an
// inspector reference was left empty is indistinguishable from a broken shader, and this
// project has burned several build cycles on exactly that.
//
// THE CHILD IS ON LAYER 0 AND CARRIES NO COLLIDER. A child on the floor layer would be
// picked up by the brush's own raycasts — the navigation grid would then grow on top of
// its own visualisation, upward, forever. That is not hypothetical: it is the
// "runtime-spawned children break raycasts" trap this project has hit before.

using UnityEngine;

namespace VRMP.Navigation
{
    [DisallowMultipleComponent]
    public class NavRayDebugDraw : MonoBehaviour
    {
        /// <summary>What a reported ray found. Drives the colour.</summary>
        public enum Outcome
        {
            /// <summary>Hit something walkable.</summary>
            Walkable,

            /// <summary>Hit something, but not somewhere to stand.</summary>
            Blocked,

            /// <summary>Hit nothing at all.</summary>
            Miss,
        }

        [Header("Window")]
        [Tooltip("How many recent rays to keep on screen. Small on purpose: the fill casts " +
                 "~1000 a frame, and drawing them all is a wall of lines that says nothing.")]
        [Range(8, 512)]
        [SerializeField] private int _capacity = 96;

        [Tooltip("Seconds a ray stays visible. Short enough to read as motion rather than " +
                 "accumulating into a solid block.")]
        [Min(0.05f)]
        [SerializeField] private float _lifetime = 0.5f;

        [Header("Colour")]
        [SerializeField] private Color _walkableColor = new(0.3f, 1f, 0.4f, 0.9f);
        [SerializeField] private Color _blockedColor = new(1f, 0.3f, 0.25f, 0.9f);
        [SerializeField] private Color _missColor = new(0.6f, 0.6f, 0.6f, 0.35f);

        private struct Entry
        {
            public Vector3 From, To;
            public Outcome Result;
            public float Time;
        }

        private Entry[] _ring;
        private int _next;
        private int _live;

        private GameObject _child;
        private MeshFilter _filter;
        private MeshRenderer _renderer;
        private Mesh _mesh;

        private Vector3[] _verts;
        private Color[] _colors;
        private int[] _indices;

        private static NavRayDebugDraw _instance;

        /// <summary>
        /// Report a ray. Safe to call from anywhere, including when no instance exists —
        /// the systems that cast rays should not have to care whether the visualiser is
        /// switched on.
        /// </summary>
        public static void Report(Vector3 from, Vector3 to, Outcome result)
        {
            if (_instance == null || !_instance.isActiveAndEnabled) return;
            _instance.Add(from, to, result);
        }

        /// <summary>True when something is listening. Callers check this before doing any
        /// work purely for the visualiser.</summary>
        public static bool IsListening => _instance != null && _instance.isActiveAndEnabled;

        private void OnEnable()
        {
            _instance = this;

            _ring = new Entry[_capacity];
            _next = 0;
            _live = 0;
        }

        private void OnDisable()
        {
            if (_instance == this) _instance = null;

            // The renderer outlives a disable otherwise, freezing the last rays on screen.
            if (_renderer != null) _renderer.enabled = false;
        }

        private void OnDestroy()
        {
            // Generated meshes are not garbage collected.
            if (_mesh != null) Destroy(_mesh);
        }

        private void Add(Vector3 from, Vector3 to, Outcome result)
        {
            if (_ring == null || _ring.Length == 0) return;

            _ring[_next] = new Entry
            {
                From = from,
                To = to,
                Result = result,
                Time = Time.unscaledTime,
            };

            _next = (_next + 1) % _ring.Length;
            if (_live < _ring.Length) _live++;
        }

        /// <summary>
        /// Rebuild the line mesh.
        ///
        /// LateUpdate because the rays are reported during Update, and a mesh built in
        /// Update would be a frame behind whichever system ran after this one.
        /// </summary>
        private void LateUpdate()
        {
            if (_live == 0)
            {
                if (_renderer != null) _renderer.enabled = false;
                return;
            }

            EnsureChild();
            if (_mesh == null) return;

            float now = Time.unscaledTime;
            int written = 0;

            for (int i = 0; i < _live; i++)
            {
                var e = _ring[i];

                float age = now - e.Time;
                if (age > _lifetime) continue;

                // Fade out rather than popping, so a burst reads as a sweep.
                float strength = 1f - (age / _lifetime);

                var c = e.Result switch
                {
                    Outcome.Walkable => _walkableColor,
                    Outcome.Blocked => _blockedColor,
                    _ => _missColor,
                };
                c.a *= strength;

                _verts[written] = e.From;
                _colors[written] = c;
                written++;

                _verts[written] = e.To;
                _colors[written] = c;
                written++;
            }

            if (written == 0)
            {
                _renderer.enabled = false;
                _live = 0;
                return;
            }

            // Unused slots are collapsed onto the origin rather than resizing the arrays
            // every frame. A degenerate segment draws nothing.
            for (int i = written; i < _verts.Length; i++)
            {
                _verts[i] = Vector3.zero;
                _colors[i] = Color.clear;
            }

            _mesh.SetVertices(_verts);
            _mesh.SetColors(_colors);
            _mesh.SetIndices(_indices, MeshTopology.Lines, 0, calculateBounds: true);

            // Explicitly: re-setting the same indices every frame left the bounds frozen
            // at the first frame's rays on device, so the camera culled the lines by a box
            // somewhere else (see BrushRing — same pattern, same bug, 2026-11-06).
            _mesh.RecalculateBounds();

            _renderer.enabled = true;
        }

        private void EnsureChild()
        {
            if (_child != null) return;

            _child = new GameObject("[NavRays]");
            _child.transform.SetParent(transform, false);
            _child.transform.localPosition = Vector3.zero;
            _child.transform.localRotation = Quaternion.identity;
            _child.transform.localScale = Vector3.one;

            // NOT the floor layer, and no collider — see the file header.
            _child.layer = 0;

            _filter = _child.AddComponent<MeshFilter>();
            _renderer = _child.AddComponent<MeshRenderer>();

            _renderer.sharedMaterial = GetSharedMaterial();
            _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            _renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;

            int capacity = _ring.Length * 2;
            _verts = new Vector3[capacity];
            _colors = new Color[capacity];
            _indices = new int[capacity];
            for (int i = 0; i < capacity; i++) _indices[i] = i;

            _mesh = new Mesh { name = "NavRays" };
            _mesh.MarkDynamic();
            _filter.sharedMesh = _mesh;
        }

        private static Material _sharedMaterial;

        /// <summary>
        /// One material for every instance and every session.
        ///
        /// Reuses VRMP/NavMeshWire's replacement — the vertex-colour unlit line shader
        /// this project already ships. Built from the shader rather than referenced as an
        /// asset so there is no inspector field to leave empty.
        /// </summary>
        private static Material GetSharedMaterial()
        {
            if (_sharedMaterial != null) return _sharedMaterial;

            // VRMP/NavRays passes vertex colour straight through, which is the whole
            // point: the colour carries the outcome. Unlit/Color would draw every ray one
            // flat tint, and FloorWire would remap it through the floor's own scheme.
            //
            // ⚠ Like every Shader.Find here, this is stripped from a player build unless
            // it is in Graphics > Always Included Shaders. That is exactly the failure
            // this component exists to make visible, so it fails loudly rather than
            // drawing nothing.
            var sh = Shader.Find("VRMP/NavRays");
            if (sh == null)
            {
                Debug.LogError("[NavRayDebugDraw] Shader 'VRMP/NavRays' not found. Add it " +
                               "to Project Settings > Graphics > Always Included Shaders — " +
                               "nothing in a scene references it, so the build strips it.");
                return null;
            }

            _sharedMaterial = new Material(sh)
            {
                name = "NavRays (runtime)",
                hideFlags = HideFlags.HideAndDontSave,
            };

            return _sharedMaterial;
        }
    }
}
