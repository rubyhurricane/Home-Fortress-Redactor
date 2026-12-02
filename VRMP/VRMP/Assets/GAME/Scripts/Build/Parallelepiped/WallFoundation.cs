// WallFoundation.cs
// Fills the gap between a wall's base and a floor that is LOWER than it.
//
// A wall's base is one flat plane, seated on the floor under its centre. The floor is
// sculpted (slopes, pits), so toward a wall's ends it can fall away and leave a slit under
// the wall. This hangs a strip of the wall's own material from the base down to the floor
// along its whole length, so there is never a void under a wall.
//
// DERIVED, NOT STORED. Nothing here is saved: the strip is recomputed from the wall's pose
// and the floor, so a loaded room, an undo, a joint stretch and a sculpting stroke all end
// the same way. It moves no transform and has no collider, so it cannot join a reactive
// transform loop or become ground for anything.
//
// The floor profile comes from FloorProbe (exact, from the triangulation), not raycasts.
//
// WHERE THE STRIP STOPS
// - over a hole in the floor, or past the edge of the storey the wall stands on, there is
//   no surface to meet: nothing is hung there;
// - a drop deeper than MaxDepth is clamped, so a wall over a deep pit does not grow a
//   multi-metre curtain.
// Only the storey the wall stands on is considered, so a wall on the upper floor's edge
// never reaches down to the ground floor.
//
// LOOKING LIKE THE WALL, AND STILL BEING TOLD APART FROM IT
// The strip is exactly the wall's thickness and uses the wall's own material, so it reads as
// the same wall. That material is the outline shader (SelectionOutline): it draws the edges
// of ONE box per renderer, set in a property block. The foundation therefore does what
// Selectable does for the wall: mirrors the wall's current state material (normal / hovered
// / selected) and gives itself its own box. Its edges then fall on the seam under the wall
// and at its own ends, which is what separates foundation from wall.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Floor;

namespace VRMP.Build.Parallelepiped
{
    [DisallowMultipleComponent]
    public class WallFoundation : MonoBehaviour
    {
        /// <summary>Deepest the strip is drawn, in metres.</summary>
        public const float MaxDepth = 3f;

        // Below this a gap is not a gap. Also what separates "floor at the base" from
        // "floor below the base" when the wall sits right on it.
        private const float MinDepth = 0.002f;


        // How far above the base a storey's surface may be and still be the one the wall
        // stands on. Generous: the base follows the floor under the wall's CENTRE, so over
        // a slope the surface elsewhere under the wall is higher or lower than the base.
        private const float PickReach = 1.0f;

        private WallTag _wall;
        private MeshRenderer _source;       // the wall's own renderer: material donor
        private GameObject _go;
        private MeshFilter _filter;
        private MeshRenderer _renderer;
        private Mesh _mesh;
        private Material _mirrored;         // the wall material last copied onto the strip

        private bool _dirty = true;
        private bool _frozen;               // true while the dollhouse view is open
        private Vector3 _lastPos, _lastScale;
        private Quaternion _lastRot;

        private static readonly List<FloorProbe.Span>[] _profiles =
            { new List<FloorProbe.Span>(32), new List<FloorProbe.Span>(32) };

        private readonly List<Vector3> _verts = new(64);
        private readonly List<Vector3> _normals = new(64);
        private readonly List<Vector2> _uvs = new(64);
        private readonly List<int> _tris = new(96);

        // Depth at each wall end, per face, for the end caps. [face, 0=start 1=end]
        private readonly float[,] _endDepth = new float[2, 2];

        private void Awake() => _wall = GetComponent<WallTag>();

        private void OnEnable()
        {
            FloorLevel.SurfaceChanged += OnSurfaceChanged;
            _dirty = true;
        }

        private void OnDisable() => FloorLevel.SurfaceChanged -= OnSurfaceChanged;

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
        }

        private void OnSurfaceChanged(FloorLevel _) => _dirty = true;

        /// <summary>Recompute on the next LateUpdate.</summary>
        public void MarkDirty() => _dirty = true;

        // LateUpdate, so a wall moved this frame by a drag, a joint stretch or a resize arrow
        // is already where it is going to be drawn. Comparing the pose catches every one of
        // those without a hook in any of them.
        private void LateUpdate()
        {
            // DOLLHOUSE VIEW: FROZEN.
            //
            // The view shrinks and moves the whole world pivot, so every wall's WORLD pose
            // changes on every frame the player holds the model — and the pose comparison
            // below would rebuild the strip each time. It would also be rebuilt wrongly:
            // the thresholds are in world metres, and the floor heights it reads are in a
            // pivot that is no longer metre-scaled.
            //
            // Nothing needs recomputing. The strip is a child in the wall's own local space,
            // so it shrinks and moves with the wall exactly, and nothing can edit the house
            // in this view. The view also swaps the materials of every renderer under the
            // pivot (this strip included), which SyncLook must not fight. On leaving, one
            // refresh from the restored pose brings everything back in step.
            if (VRMP.Modes.DollhouseViewController.IsActive)
            {
                _frozen = true;
                return;
            }
            if (_frozen)
            {
                _frozen = false;
                _dirty = true;
            }

            // The wall's material changes with its state (hovered, selected), and the strip
            // has to change with it or it would stay plain while the wall lights up.
            SyncLook(force: false);

            Transform t = transform;
            if (!_dirty && t.position == _lastPos && t.rotation == _lastRot &&
                t.localScale == _lastScale)
                return;

            _lastPos = t.position; _lastRot = t.rotation; _lastScale = t.localScale;
            _dirty = false;
            Refresh();
        }

        /// <summary>Rebuild the strip now from the wall's current pose and the floor.</summary>
        public void Refresh()
        {
            if (_wall == null) _wall = GetComponent<WallTag>();
            if (_wall == null || !FloorProbe.Available) { Hide(); return; }

            Bounds b = _wall.LocalBounds;
            float baseY = _wall.BottomY;
            Vector3 a = _wall.EndA, e = _wall.EndB;

            // Which storey is this wall standing on? The one it remembers; only a wall that was
            // never told is judged by where its base is.
            FloorLevel level = null;
            var data = GetComponent<WallDataTag>();
            if (data != null)
            {
                if (!data.HasFloor) data.BindFloorFromGeometry();
                if (data.HasFloor) level = data.Floor;
            }
            if (level == null)
            {
                Vector3 centre = (a + e) * 0.5f;
                if (!FloorProbe.TryPick(centre, baseY + PickReach, out level, out _))
                {
                    Hide();
                    return;
                }
            }

            // The two long faces, each with its own profile: the floor can slope ACROSS a
            // wall as well as along it, and a single centreline would leave a sliver of gap
            // on the low side.
            Vector3 right = transform.right; right.y = 0f;
            right = right.sqrMagnitude > 1e-8f ? right.normalized : Vector3.right;
            float halfThickness = b.extents.x * Mathf.Abs(transform.lossyScale.x);

            bool any = false;
            for (int f = 0; f < 2; f++)
            {
                Vector3 off = right * ((f == 0 ? -1f : 1f) * halfThickness);
                if (!FloorProbe.ProfileAlong(level, a + off, e + off, _profiles[f])) continue;

                var spans = _profiles[f];
                for (int i = 0; i < spans.Count && !any; i++)
                {
                    if (!spans[i].Live) continue;
                    any = baseY - spans[i].Y0 > MinDepth || baseY - spans[i].Y1 > MinDepth;
                }
            }

            if (!any) { Hide(); return; }

            Build(b, baseY);
        }

        // --- Geometry ----------------------------------------------------------------

        private void Build(Bounds b, float baseY)
        {
            _verts.Clear(); _normals.Clear(); _uvs.Clear(); _tris.Clear();
            System.Array.Clear(_endDepth, 0, _endDepth.Length);

            // UV density follows localScale, exactly as HoledBoxMeshBuilder does, so the
            // strip's texture lines up with the wall's face above it.
            Vector3 scale = transform.localScale;
            float uvZ = Mathf.Abs(scale.z), uvY = Mathf.Abs(scale.y);
            float worldToLocalY = 1f / Mathf.Max(1e-6f, Mathf.Abs(transform.lossyScale.y));

            for (int f = 0; f < 2; f++)
                BuildFace(f, b, baseY, uvZ, uvY, worldToLocalY);

            BuildCap(0, b, worldToLocalY);
            BuildCap(1, b, worldToLocalY);

            if (_verts.Count == 0) { Hide(); return; }

            EnsureObject();
            _mesh.Clear();
            _mesh.SetVertices(_verts);
            _mesh.SetNormals(_normals);
            _mesh.SetUVs(0, _uvs);
            _mesh.SetTriangles(_tris, 0);
            _mesh.RecalculateBounds();

            _go.SetActive(true);

            // The mesh (and so its box) just changed.
            SyncLook(force: true);
        }

        /// <summary>One long face: a strip of quads along its floor profile.</summary>
        private void BuildFace(int face, Bounds b, float baseY, float uvZ, float uvY,
                               float worldToLocalY)
        {
            var spans = _profiles[face];
            float x = face == 0 ? b.min.x : b.max.x;
            Vector3 normal = face == 0 ? Vector3.left : Vector3.right;

            bool open = false;           // is a strip in progress?
            float lastS = 0f, lastD = 0f;

            for (int i = 0; i < spans.Count; i++)
            {
                var sp = spans[i];
                if (!sp.Live) { open = false; continue; }

                float d0 = baseY - sp.Y0, d1 = baseY - sp.Y1;

                if (!open || Mathf.Abs(sp.S0 - lastS) > 1e-4f)
                {
                    open = true;
                    lastS = sp.S0;
                    lastD = Mathf.Clamp(d0, 0f, MaxDepth);
                    NoteEnd(face, sp.S0, lastD);
                }

                // A span that crosses the base plane has depth on one side only: split it at
                // the crossing so the strip's edge follows the floor instead of cutting the
                // corner.
                if ((d0 > 0f) != (d1 > 0f) && !Mathf.Approximately(d0, d1))
                {
                    float sx = sp.S0 + (sp.S1 - sp.S0) * (d0 / (d0 - d1));
                    EmitQuad(face, x, normal, b, lastS, lastD, sx, 0f, uvZ, uvY, worldToLocalY);
                    lastS = sx; lastD = 0f;
                }

                float nd = Mathf.Clamp(d1, 0f, MaxDepth);
                EmitQuad(face, x, normal, b, lastS, lastD, sp.S1, nd, uvZ, uvY, worldToLocalY);
                lastS = sp.S1; lastD = nd;
                NoteEnd(face, sp.S1, nd);
            }
        }

        private void NoteEnd(int face, float s, float depth)
        {
            if (s <= 1e-4f) _endDepth[face, 0] = depth;
            if (s >= 1f - 1e-4f) _endDepth[face, 1] = depth;
        }

        private float Z(Bounds b, float s) => b.min.z + s * b.size.z;

        private void EmitQuad(int face, float x, Vector3 normal, Bounds b,
                              float s0, float d0, float s1, float d1,
                              float uvZ, float uvY, float worldToLocalY)
        {
            if (d0 <= MinDepth && d1 <= MinDepth) return;

            float z0 = Z(b, s0), z1 = Z(b, s1);
            float top = b.min.y;
            float bot0 = top - d0 * worldToLocalY, bot1 = top - d1 * worldToLocalY;

            // v is measured from the wall's base, so it runs continuously into the wall's
            // own texture and goes negative downward.
            float u0 = (z0 - b.min.z) * uvZ, u1 = (z1 - b.min.z) * uvZ;
            AddQuad(
                new Vector3(x, top, z0), new Vector3(x, top, z1),
                new Vector3(x, bot1, z1), new Vector3(x, bot0, z0),
                normal,
                new Vector2(u0, 0f), new Vector2(u1, 0f),
                new Vector2(u1, -d1 * worldToLocalY * uvY),
                new Vector2(u0, -d0 * worldToLocalY * uvY));
        }

        /// <summary>
        /// The wall's end, closed off. Wall ends are flat UV (one texel) like the walls
        /// themselves, so there is nothing to line up.
        /// </summary>
        private void BuildCap(int end, Bounds b, float worldToLocalY)
        {
            float dL = _endDepth[0, end], dR = _endDepth[1, end];
            if (dL <= MinDepth && dR <= MinDepth) return;

            float z = end == 0 ? b.min.z : b.max.z;
            float top = b.min.y;
            Vector3 normal = end == 0 ? Vector3.back : Vector3.forward;

            AddQuad(
                new Vector3(b.min.x, top, z), new Vector3(b.max.x, top, z),
                new Vector3(b.max.x, top - dR * worldToLocalY, z),
                new Vector3(b.min.x, top - dL * worldToLocalY, z),
                normal, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
        }

        /// <summary>Four corners in order around the quad; winding is fixed to face
        /// <paramref name="normal"/> whichever way the corners were given.</summary>
        private void AddQuad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 normal,
                             Vector2 u0, Vector2 u1, Vector2 u2, Vector2 u3)
        {
            // Cross of the diagonals gives the winding normal even when one corner pair
            // coincides (depth 0 at one end makes the quad a triangle).
            Vector3 c = Vector3.Cross(p2 - p0, p3 - p1);
            if (c.sqrMagnitude < 1e-14f) return;

            int i0 = _verts.Count;
            _verts.Add(p0); _verts.Add(p1); _verts.Add(p2); _verts.Add(p3);
            _normals.Add(normal); _normals.Add(normal); _normals.Add(normal); _normals.Add(normal);
            _uvs.Add(u0); _uvs.Add(u1); _uvs.Add(u2); _uvs.Add(u3);

            if (Vector3.Dot(c, normal) >= 0f)
            {
                _tris.Add(i0); _tris.Add(i0 + 1); _tris.Add(i0 + 2);
                _tris.Add(i0); _tris.Add(i0 + 2); _tris.Add(i0 + 3);
            }
            else
            {
                _tris.Add(i0); _tris.Add(i0 + 2); _tris.Add(i0 + 1);
                _tris.Add(i0); _tris.Add(i0 + 3); _tris.Add(i0 + 2);
            }
        }

        // --- Object ----------------------------------------------------------------------

        private void EnsureObject()
        {
            if (_go != null) return;

            _go = new GameObject("Foundation");
            _go.layer = gameObject.layer;
            _go.transform.SetParent(transform, false);   // identity: shares the wall's frame
            _go.AddComponent<WallFoundationPiece>();

            _filter = _go.AddComponent<MeshFilter>();
            _renderer = _go.AddComponent<MeshRenderer>();

            _mesh = new Mesh { name = "WallFoundation" };
            _mesh.MarkDynamic();
            _filter.sharedMesh = _mesh;        // sharedMesh, never .mesh

            // The wall's renderer, found AFTER the child exists would include our own, so
            // resolve it from the wall's other children first. IsDecoration skips frames.
            foreach (var r in GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r == _renderer) continue;
                if (VRMP.Build.Openings.OpeningDecoration.IsDecoration(r)) continue;
                _source = r;
                break;
            }
        }

        /// <summary>
        /// Show what the wall shows. The wall's material is an outline-shader copy for its
        /// current state; that shader tests edges against ONE box per renderer, supplied in
        /// a property block (Selectable does this for the wall). Copying only the material
        /// left the strip with no box, so its edges were drawn in the wrong places.
        /// The strip gets its OWN box, so its edges land on the seam under the wall and at
        /// its own ends — which is what tells foundation from wall.
        /// </summary>
        private void SyncLook(bool force)
        {
            if (_go == null || !_go.activeSelf || _source == null) return;

            Material mat = _source.sharedMaterial;
            if (!force && mat == _mirrored) return;
            _mirrored = mat;

            _renderer.sharedMaterial = mat;
            if (VRMP.Modes.SelectionOutline.IsOutlineMaterial(mat))
                VRMP.Modes.SelectionOutline.ApplyBlock(_renderer, true);
            else
                _renderer.SetPropertyBlock(null);
        }

        private void Hide()
        {
            if (_go != null && _go.activeSelf) _go.SetActive(false);
        }
    }
}
