// CeilingPreview.cs
// The live outline of the contour being drawn, shown from the third point on.
//
// IT DRAWS THE PLAN, NOT THE TAPS. CeilingMeshBuilder.Plan decides the outline's order
// (untangled if the taps crossed) and the triangles; the preview draws that same answer —
// the outline in build order and every interior edge of the triangles — so what the
// player sees before pressing A is exactly the mesh A makes, crossings already removed.
//
// WHY THE THIRD POINT. Two points are a line — there is nothing to preview that the
// two beads do not already say. Three are the fewest that enclose an area, which is
// also CeilingMeshBuilder.MinPoints, so the preview appears exactly when there is
// first a surface to appear.
//
// IT CREATES ITSELF, like FloorWireOverlay and FloorBrushHighlight: the component makes
// its own child, renderer, mesh and material, and nothing about it is wired in the
// editor. A guide that silently fails to appear because an inspector reference was left
// empty is indistinguishable from a broken shader, and this project has already paid for
// that class of invisible failure several times over.
//
// ⚠ THE CHILD CARRIES NO COLLIDER AND SITS ON LAYER 0. A preview object on the ceiling
// layer would be picked up by the tool's own ray and by the marker raycast — the
// "runtime-spawned children break raycasts" trap. It must be invisible to every physics
// query: it is a HUD element that happens to live in world space.
//
// SHADER REUSED, NOT WRITTEN. VRMP/FloorWire already draws world-space lines with
// ZWrite Off (so it never occludes anything) and a distance fade. Its depth test is a
// material property, LessEqual for the floor grid; this material sets it to Always so
// the outline shows through the walls it is being drawn on. It is
// also ALREADY in Always Included Shaders — a new shader would be stripped from the
// build and work only in the Editor, which is exactly how that bug reaches a headset.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Ceiling
{
    /// <summary>
    /// Line-mesh helpers shared by the contour preview and the built panels' wire
    /// (CeilingSurfaceWire), so both draw a layout the same way, in the same material.
    /// </summary>
    public static class CeilingWire
    {
        // Vertex-colour tags, matching FloorWire's shader: R selects which of the three
        // configured colours a segment takes.
        public const byte KindInterior = 0;      // interior edges of the triangles
        public const byte KindBoundary = 128;    // the outline of the room
        public const byte KindVertex = 255;      // the dot at each tapped point

        private static Material _sharedMaterial;

        /// <summary>
        /// The outline of <paramref name="layout"/> in build order, plus (optionally) every
        /// interior edge of its triangles, each once.
        /// </summary>
        public static void AppendLayout(CeilingLayout layout, bool interior,
                                        List<Vector3> verts, List<Color32> colors,
                                        List<int> indices, HashSet<long> drawn)
        {
            var pts = layout.Points;
            var outline = layout.Outline;
            int m = outline.Count;

            for (int i = 0; i < m; i++)
                AddSegment(pts[outline[i]], pts[outline[(i + 1) % m]], KindBoundary,
                           verts, colors, indices);

            if (!interior) return;

            var tris = layout.Triangles;
            long stride = layout.CentreIndex + 1;

            drawn.Clear();
            for (int t = 0; t < tris.Count; t += 3)
            {
                for (int e = 0; e < 3; e++)
                {
                    int u = tris[t + e], v = tris[t + (e + 1) % 3];
                    if (layout.IsOutlineEdge(u, v)) continue;   // drawn above

                    if (!drawn.Add(Mathf.Min(u, v) * stride + Mathf.Max(u, v))) continue;
                    AddSegment(layout.Vertex(u), layout.Vertex(v), KindInterior,
                               verts, colors, indices);
                }
            }
        }

        public static void AddSegment(Vector3 a, Vector3 b, byte kind,
                                      List<Vector3> verts, List<Color32> colors, List<int> indices)
        {
            var c = new Color32(kind, 0, 0, 255);

            indices.Add(verts.Count);
            verts.Add(a);
            colors.Add(c);

            indices.Add(verts.Count);
            verts.Add(b);
            colors.Add(c);
        }

        /// <summary>
        /// A world-space child carrying a line renderer: layer 0, NO COLLIDER, disabled
        /// until there is something to show. See CeilingPreview's header for why each.
        /// </summary>
        public static MeshRenderer CreateChild(Transform parent, string name, out MeshFilter filter)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent, false);
            child.transform.localPosition = Vector3.zero;
            child.transform.localRotation = Quaternion.identity;
            child.transform.localScale = Vector3.one;

            // Layer 0 and NO COLLIDER — this must never answer a physics query.
            child.layer = 0;

            filter = child.AddComponent<MeshFilter>();
            var renderer = child.AddComponent<MeshRenderer>();

            renderer.sharedMaterial = SharedMaterial();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            renderer.enabled = false;
            return renderer;
        }

        /// <summary>Upload the lists into <paramref name="mesh"/> as one Lines submesh.</summary>
        public static void Upload(Mesh mesh, List<Vector3> verts, List<Color32> colors, List<int> indices)
        {
            mesh.Clear();
            mesh.SetVertices(verts);
            mesh.SetColors(colors);
            mesh.SetIndices(indices, MeshTopology.Lines, 0, true);
            mesh.RecalculateBounds();
        }

        /// <summary>
        /// The line material, shared by every ceiling wire.
        ///
        /// VRMP/FloorWire is reused deliberately: it already does exactly this job, and
        /// it is already listed in Project Settings > Graphics > Always Included Shaders.
        /// A shader that nothing in a scene references is STRIPPED FROM THE BUILD, while
        /// Shader.Find still resolves it in the Editor — so a new shader here would work
        /// every time it was tested and be missing on the headset.
        /// </summary>
        public static Material SharedMaterial()
        {
            if (_sharedMaterial != null) return _sharedMaterial;

            var sh = Shader.Find("VRMP/FloorWire");
            if (sh == null)
            {
                Debug.LogError("[CeilingWire] Shader 'VRMP/FloorWire' not found. It is " +
                               "expected in Project Settings > Graphics > Always Included " +
                               "Shaders — without it the ceiling wire cannot draw.");
                return null;
            }

            _sharedMaterial = new Material(sh) { name = "CeilingWire (runtime)" };
            _sharedMaterial.hideFlags = HideFlags.HideAndDontSave;

            // The wire shader fades with distance, tuned for a 60x60 floor grid seen
            // across a room. A ceiling is a dozen metres of line at most and must stay
            // fully readable at the far wall, so the fade is pushed out of the way.
            if (_sharedMaterial.HasProperty("_FadeStart")) _sharedMaterial.SetFloat("_FadeStart", 30f);
            if (_sharedMaterial.HasProperty("_FadeEnd")) _sharedMaterial.SetFloat("_FadeEnd", 60f);
            if (_sharedMaterial.HasProperty("_FadeMin")) _sharedMaterial.SetFloat("_FadeMin", 1f);
            if (_sharedMaterial.HasProperty("_WireStrength")) _sharedMaterial.SetFloat("_WireStrength", 1f);

            // The floor grid hides behind walls; a ceiling's outline lies ON the wall tops
            // and would sink into them, so it keeps drawing through everything.
            if (_sharedMaterial.HasProperty("_ZTest"))
                _sharedMaterial.SetFloat("_ZTest", (float)UnityEngine.Rendering.CompareFunction.Always);

            return _sharedMaterial;
        }
    }

    [DisallowMultipleComponent]
    public class CeilingPreview : MonoBehaviour
    {
        private const byte KindBoundary = CeilingWire.KindBoundary;
        private const byte KindVertex = CeilingWire.KindVertex;

        [Tooltip("Half-length of the cross drawn at each contour point, in metres. " +
                 "Lines topology has no dependable point primitive on mobile GL ES / " +
                 "Vulkan, so a point is two short crossed segments.")]
        [SerializeField] private float _dotSize = 0.05f;

        [Tooltip("Draw the interior edges of the triangles, so the preview shows the " +
                 "actual mesh that will be built rather than just its outline.")]
        [SerializeField] private bool _showFan = true;

        private MeshFilter _filter;
        private MeshRenderer _renderer;
        private Mesh _mesh;

        private readonly List<Vector3> _verts = new(64);
        private readonly List<Color32> _colors = new(64);
        private readonly List<int> _indices = new(128);

        private readonly CeilingLayout _layout = new();
        private readonly HashSet<long> _drawnEdges = new();

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
        }

        /// <summary>
        /// Draw the outline for these world-space points, or hide it when there are
        /// fewer than three.
        ///
        /// Takes resolved WORLD positions rather than the anchors, because the caller
        /// already resolves them every frame to place the beads — resolving them twice
        /// would let the preview and the markers disagree for a frame whenever a wall
        /// moved between the two calls.
        /// </summary>
        public void Show(IReadOnlyList<Vector3> points)
        {
            int n = points != null ? points.Count : 0;

            if (n < CeilingMeshBuilder.MinPoints)
            {
                Hide();
                return;
            }

            EnsureChild();
            if (_renderer == null) return;

            Rebuild(points, n);
            _renderer.enabled = true;
        }

        public void Hide()
        {
            if (_renderer != null) _renderer.enabled = false;
        }

        private void Rebuild(IReadOnlyList<Vector3> points, int n)
        {
            if (_mesh == null)
            {
                _mesh = new Mesh { name = "CeilingPreview" };
                _mesh.MarkDynamic();
            }

            _verts.Clear();
            _colors.Clear();
            _indices.Clear();

            if (CeilingMeshBuilder.Plan(points, _layout))
            {
                // 1. The outline, CLOSED and in the order it will be BUILT — untangled if
                //    the taps crossed, so a skipped corner shows up as the room it will be,
                //    not as the bow-tie the taps drew. The closing segment is what shows
                //    the player the shape they are about to get rather than the path they
                //    have walked.
                // 2. The triangles' interior edges: spokes for a fan, diagonals for a
                //    room no single point can see. On a ring with a raised corner this is
                //    what shows the hip (or the fold) forming.
                CeilingWire.AppendLayout(_layout, _showFan, _verts, _colors, _indices, _drawnEdges);
            }
            else
            {
                // No area yet — the points are in a line. Just the path, closed.
                for (int i = 0; i < n; i++)
                    AddSegment(points[i], points[(i + 1) % n], KindBoundary);
            }

            // 3. A cross at each tapped point.
            if (_dotSize > 0f)
                for (int i = 0; i < n; i++) AddDot(points[i]);

            // The points are WORLD positions; this child hangs off the controller's object
            // on the rig, which nothing guarantees is at identity. Put them into the
            // child's own space so the outline is drawn exactly where the beads are,
            // wherever the rig holder happens to be.
            if (_filter != null)
            {
                var self = _filter.transform;
                for (int v = 0; v < _verts.Count; v++)
                    _verts[v] = self.InverseTransformPoint(_verts[v]);
            }

            CeilingWire.Upload(_mesh, _verts, _colors, _indices);

            if (_filter != null) _filter.sharedMesh = _mesh;
        }

        private void AddSegment(Vector3 a, Vector3 b, byte kind) =>
            CeilingWire.AddSegment(a, b, kind, _verts, _colors, _indices);

        private void AddDot(Vector3 p)
        {
            float d = _dotSize;

            // Axis-aligned in XZ: the points sit on wall tops, so a horizontal cross
            // reads cleanly from below, which is where the player is standing.
            AddSegment(p + new Vector3(-d, 0f, 0f), p + new Vector3(d, 0f, 0f), KindVertex);
            AddSegment(p + new Vector3(0f, 0f, -d), p + new Vector3(0f, 0f, d), KindVertex);
        }

        private void EnsureChild()
        {
            if (_renderer != null) return;
            _renderer = CeilingWire.CreateChild(transform, "[CeilingPreview]", out _filter);
        }
    }
}
