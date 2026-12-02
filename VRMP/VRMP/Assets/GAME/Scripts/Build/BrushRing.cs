// BrushRing.cs
// A flat outline circle on the ground at a brush's aim point — the radius indicator
// shared by the floor and navigation brushes.
//
// WHY ITS OWN GEOMETRY
// Every other way of showing a brush lights up something that already exists: points
// inside the radius, a disc in the floor's own shader, crosses on the grid. Each one
// shows nothing where there is nothing — an empty navigation grid, or past the edge of
// the floor, which is exactly where the floor brush grows new floor. The 2026-11-06
// device log showed the floor aim staying valid there while the disc vanished, because
// the disc had no surface to be drawn on. The ring is drawn from the brush itself and
// does not care what lies under it.
//
// FLAT, NOT DRAPED. Draping over relief would need a raycast per segment — 48 rays a
// frame for a cosmetic outline — and both brushes select in plan (XZ), so a flat ring
// is the honest picture of what they act on.
//
// DRAWN WITH VRMP/NavRays: an unlit line pass that passes vertex colour through, in the
// Overlay queue with ZTest Always, so relief or a wall cannot swallow the ring.
//
// A plain class, not a component: the owner (a self-spawned highlight publisher)
// creates it, feeds it every LateUpdate and destroys it with itself.

using UnityEngine;
using UnityEngine.Rendering;

namespace VRMP.Build
{
    public sealed class BrushRing
    {
        private const string ShaderName = "VRMP/NavRays";

        private readonly Transform _parent;
        private readonly string _name;
        private readonly int _segments;

        private GameObject _child;
        private MeshRenderer _renderer;
        private Mesh _mesh;
        private Vector3[] _verts;
        private Color[] _colors;
        private int[] _indices;
        private bool _shaderErrorLogged;

        public BrushRing(Transform parent, string name, int segments)
        {
            _parent = parent;
            _name = name;
            _segments = Mathf.Clamp(segments, 12, 128);
        }

        /// <summary>
        /// Draw the ring at <paramref name="centre"/>, raised by <paramref name="lift"/>.
        /// Colour alpha is multiplied by <paramref name="strength"/>; at zero the ring hides.
        /// </summary>
        public void Draw(Vector3 centre, float radius, Color color, float strength, float lift)
        {
            if (strength <= 0.001f || radius <= 0f)
            {
                Hide();
                return;
            }

            Ensure();
            if (_mesh == null) return;

            var c = color;
            c.a *= strength;

            float step = Mathf.PI * 2f / _segments;
            var up = Vector3.up * lift;

            for (int i = 0; i < _segments; i++)
            {
                float a0 = i * step;
                float a1 = (i + 1) * step;

                _verts[i * 2] = centre + up +
                    new Vector3(Mathf.Cos(a0) * radius, 0f, Mathf.Sin(a0) * radius);
                _verts[i * 2 + 1] = centre + up +
                    new Vector3(Mathf.Cos(a1) * radius, 0f, Mathf.Sin(a1) * radius);

                _colors[i * 2] = c;
                _colors[i * 2 + 1] = c;
            }

            _mesh.SetVertices(_verts);
            _mesh.SetColors(_colors);
            _mesh.SetIndices(_indices, MeshTopology.Lines, 0, calculateBounds: false);

            // ⚠ BOUNDS ARE SET BY HAND, EVERY FRAME. THIS WAS THE VANISHING RING.
            //
            // SetVertices never updates bounds, and SetIndices(calculateBounds: true) with
            // the same index array every frame did not either: the 2026-11-06 device log
            // showed the renderer's bounds frozen where the ring was FIRST drawn
            // (-10.66, 0.20, -5.77, size 1×1) while the ring itself sat 9 m away with a
            // radius of 2.32. The camera frustum-culls by those bounds, so the ring was
            // drawn only when that stale box happened to be in view — and "vanished" at
            // random as the head and hand moved. The navigation ring had the same code
            // and the same bug. The ring's box is known exactly, so set it rather than
            // ask Unity to find it.
            _mesh.bounds = new Bounds(centre + up, new Vector3(radius * 2f, 0.01f, radius * 2f));

            _renderer.enabled = true;
        }

        public void Hide()
        {
            if (_renderer != null) _renderer.enabled = false;
        }

        /// <summary>Generated meshes and materials are not garbage collected.</summary>
        public void Destroy()
        {
            if (_mesh != null) Object.Destroy(_mesh);
            if (_renderer != null && _renderer.sharedMaterial != null)
                Object.Destroy(_renderer.sharedMaterial);
            if (_child != null) Object.Destroy(_child);
            _mesh = null;
            _renderer = null;
            _child = null;
        }

        private void Ensure()
        {
            // ⚠ GUARD ON EVERYTHING ACTUALLY NEEDED, AND REBUILD WHAT IS MISSING.
            //
            // Guarding on the child object alone once latched a half-built ring for the
            // rest of the session: an early return below left the child created and the
            // mesh null, the guard then skipped construction forever, and the ring never
            // came back while the brush itself kept working. Unity objects also compare
            // null once natively destroyed, so a mesh or material lost to a scene load
            // repairs itself here on the next frame.
            if (_child != null && _mesh != null &&
                _renderer != null && _renderer.sharedMaterial != null)
                return;

            if (_child == null)
            {
                _child = new GameObject(_name);
                _child.transform.SetParent(_parent, false);
            }

            // NOT the floor layer, and no collider: a ring there would be hit by the
            // brush's own raycasts and the brush would aim at its own cursor.
            _child.layer = 0;

            // GetComponent-then-Add: this method re-enters after a partial failure, and a
            // bare Add would stack duplicate components each time.
            var filter = _child.GetComponent<MeshFilter>();
            if (filter == null) filter = _child.AddComponent<MeshFilter>();

            _renderer = _child.GetComponent<MeshRenderer>();
            if (_renderer == null) _renderer = _child.AddComponent<MeshRenderer>();

            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.lightProbeUsage = LightProbeUsage.Off;
            _renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

            if (_renderer.sharedMaterial == null)
            {
                var sh = Shader.Find(ShaderName);
                if (sh == null)
                {
                    // Once: this runs every frame the brush is aimed, and a per-frame
                    // error would bury the device log it is meant to help read.
                    if (!_shaderErrorLogged)
                    {
                        _shaderErrorLogged = true;
                        Debug.LogError($"[BrushRing] Shader '{ShaderName}' not found — the " +
                                       $"'{_name}' ring cannot draw. Add it to Graphics > " +
                                       "Always Included Shaders.");
                    }
                    return;
                }

                _renderer.sharedMaterial = new Material(sh)
                {
                    name = _name + " (runtime)",
                    hideFlags = HideFlags.HideAndDontSave,
                };
            }

            int verts = _segments * 2;
            _verts = new Vector3[verts];
            _colors = new Color[verts];
            _indices = new int[verts];
            for (int i = 0; i < verts; i++) _indices[i] = i;

            if (_mesh == null)
            {
                _mesh = new Mesh { name = _name };
                _mesh.MarkDynamic();
            }

            filter.sharedMesh = _mesh;
        }
    }
}
