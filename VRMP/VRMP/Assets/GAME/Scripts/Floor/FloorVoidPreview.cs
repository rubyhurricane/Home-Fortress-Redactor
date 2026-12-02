// FloorVoidPreview.cs
// Shows what adding and cutting are about to do, before they do it: green over the
// holes and the new cells the trigger would add, red over the triangles A would cut
// (only while A is held — idle, the cut would be the whole disc, everywhere).
//
// ITS OWN SMALL MESH, built from the exact triangles and lattice cells the tool
// would touch on the next frame — not a tint on the floor. The tool does not cut a
// circle: it takes whole triangles whose centroid is inside the disc, and it grows
// whole cells, some of which do not exist yet and so have no surface to tint. Only
// geometry of its own can show either honestly. Kept apart from the floor's mesh,
// shader and wireframe so none of what already works is touched.
//
// THE SAME RULES AS THE TOOL, READ FROM THE SAME PLACES:
//   cut / restore — the centroid-in-disc test of FloorVoidTool.PaintDisc, on or
//                   off the mesh, with restored dead corners at the aim height;
//   grow          — FloorMeshData.PreviewGrowDisc, a dry run of GrowDisc itself,
//                   so the preview cannot promise cells that growth would refuse.
// While a button is held only that button's result is shown; idle shows both.
//
// REBUILT ONLY WHEN SOMETHING MOVED: the aim (1 cm), the radius, the held button,
// the storey, or its topology (a cut or a grow bumps it). Holding the hand still
// costs nothing.
//
// IT CREATES ITSELF, like FloorBrushHighlight: nothing to wire in the scene. The
// material is Assets/Resources/FloorVoidPreview.mat — loaded from Resources so the
// build keeps it and its shader without an Always Included Shaders entry.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using VRMP.Core;

namespace VRMP.Floor
{
    [DisallowMultipleComponent]
    public class FloorVoidPreview : MonoBehaviour
    {
        [Tooltip("Metres the preview is raised above the surface, so it reads as lying " +
                 "on the floor rather than inside it.")]
        [SerializeField] private float _lift = 0.006f;

        private const string MaterialResource = "FloorVoidPreview";
        private const byte KindCut = 0;     // red channel, read by the shader
        private const byte KindAdd = 255;

        private Mesh _mesh;
        private MeshRenderer _renderer;

        private readonly List<Vector3> _verts = new(1024);
        private readonly List<Color32> _colors = new(1024);
        private readonly List<int> _tris = new(1536);
        private readonly List<Vector3> _growCorners = new(256);

        // What the mesh was last built for. See the file header.
        private bool _valid;
        private FloorLevel _builtLevel;
        private int _builtTopology;
        private Vector3 _builtPoint;
        private float _builtRadius;
        private VoidAction _builtAction;
        private bool _builtOffMesh;
        private int _builtStrokeCount;

        private static FloorVoidPreview _instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureExists()
        {
            if (_instance != null) return;
            if (FindAnyObjectByType<FloorVoidPreview>() != null) return;

            var go = new GameObject("[FloorVoidPreview]");
            go.AddComponent<FloorVoidPreview>();
            DontDestroyOnLoad(go);
        }

        private void Awake()
        {
            _instance = this;

            _mesh = new Mesh { name = "FloorVoidPreview" };
            _mesh.MarkDynamic();

            var filter = GetComponent<MeshFilter>();
            if (filter == null) filter = gameObject.AddComponent<MeshFilter>();
            filter.sharedMesh = _mesh;

            _renderer = GetComponent<MeshRenderer>();
            if (_renderer == null) _renderer = gameObject.AddComponent<MeshRenderer>();
            _renderer.sharedMaterial = LoadMaterial();
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.lightProbeUsage = LightProbeUsage.Off;
            _renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

            // After the floor surface, before the menus — the wireframe's slot.
            _renderer.sortingOrder = FloorLevel.SurfaceSortingOrder + 1;
            _renderer.enabled = false;

            // NO COLLIDER, and not the floor layer: the tool's own ray must never
            // hit the preview of what it is about to do.
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            if (_mesh != null) Destroy(_mesh);
        }

        // LateUpdate: the tools act in Update, so this shows the floor as it stands
        // after this frame's cut or grow — i.e. what the NEXT frame would do.
        private void LateUpdate()
        {
            var ctrl = GameContext.Get<FloorController>();
            var sys = GameContext.Get<FloorSystem>();
            var level = sys != null ? sys.ActiveLevel : null;

            bool show = ctrl != null && ctrl.ModeActive
                        && ctrl.HasBrushPoint && !ctrl.Positioning && !ctrl.Pulling
                        && ctrl.VoidAction != VoidAction.Cancelled
                        && level != null && level.Data != null;

            if (!show)
            {
                Hide();
                return;
            }

            // In the level's own space, like its vertices: follow its transform
            // rather than parenting under it — a runtime child of the floor is the
            // kind that has broken raycasts in this project before.
            Transform t = level.transform;
            transform.SetPositionAndRotation(t.position, t.rotation);
            transform.localScale = t.lossyScale;

            Vector3 p = t.InverseTransformPoint(ctrl.BrushWorldPoint);
            float radius = ctrl.BrushRadius;
            VoidAction action = ctrl.VoidAction;
            bool offMesh = ctrl.AimingOffMesh;
            int topology = level.Data.TopologyVersion;
            var stroke = ctrl.VoidStrokeChanged;
            int strokeCount = stroke != null ? stroke.Count : 0;

            bool same = _valid && level == _builtLevel && topology == _builtTopology
                        && action == _builtAction && offMesh == _builtOffMesh
                        && strokeCount == _builtStrokeCount
                        && Mathf.Approximately(radius, _builtRadius)
                        && (p - _builtPoint).sqrMagnitude < 1e-4f;

            if (!same)
            {
                Build(level, p, radius, action, offMesh, stroke);

                _valid = true;
                _builtLevel = level;
                _builtTopology = topology;
                _builtPoint = p;
                _builtRadius = radius;
                _builtAction = action;
                _builtOffMesh = offMesh;
                _builtStrokeCount = strokeCount;
            }

            _renderer.enabled = _tris.Count > 0;
        }

        private void Hide()
        {
            if (_renderer != null) _renderer.enabled = false;

            // Forget what was built: while hidden the floor can move without its
            // topology changing (the two-handed grab), and a cached mesh would then
            // reappear where the floor used to be.
            _valid = false;
        }

        private void Build(FloorLevel level, Vector3 p, float radius, VoidAction action, bool offMesh,
                           IReadOnlyList<int> stroke)
        {
            var data = level.Data;
            _verts.Clear();
            _colors.Clear();
            _tris.Clear();

            // Exactly what FloorVoidTool.Tick would do with each button. The disc
            // acts on or off the mesh alike — aiming into a hole IS off the mesh, and
            // that is where restoring matters most.
            bool idle = action == VoidAction.None;
            bool showCut = action == VoidAction.Cutting;
            bool showRestore = idle || action == VoidAction.Adding;
            bool showGrow = idle || action == VoidAction.Adding;

            if (showCut || showRestore)
            {
                float r2 = radius * radius;

                // A restored hole's corners that carry no visible floor go to the
                // aim height (FloorVoidTool.SettleDeadCorners); show them there, not
                // at the stale height the hole was cut at.
                if (showRestore) data.FillLiveVertices(_live);

                for (int tri = 0; tri < data.TriangleCapacity; tri++)
                {
                    if (!data.IsPresent(tri)) continue;

                    bool hole = data.IsHole(tri);
                    if (hole ? !showRestore : !showCut) continue;

                    int a = data.TV(tri, 0), b = data.TV(tri, 1), c = data.TV(tri, 2);

                    // PaintDisc's test: the CENTROID inside the disc, in plan.
                    float cx = (data.VX(a) + data.VX(b) + data.VX(c)) / 3f;
                    float cz = (data.VZ(a) + data.VZ(b) + data.VZ(c)) / 3f;
                    float dx = cx - p.x, dz = cz - p.z;
                    if (dx * dx + dz * dz > r2) continue;

                    if (hole)
                        AddTriangle(Restored(data, a, p.y), Restored(data, b, p.y),
                                    Restored(data, c, p.y), KindAdd);
                    else
                        AddTriangle(data.VertexPos(a), data.VertexPos(b), data.VertexPos(c),
                                    KindCut);
                }
            }

            // WHAT THE HELD TRIGGER HAS JUST ADDED UNDER THE DISC.
            //
            // The tool runs in Update and this in LateUpdate, so by the time this
            // draws, the cells and holes under the disc are already floor — the dry
            // runs above and below find nothing left to add, and the preview used to
            // vanish for exactly as long as the trigger was held. With the surface
            // hidden in this mode, that left nothing showing where floor was being
            // built. So while adding, the triangles this stroke turned on near the
            // disc stay green too. "Near" is the grow rule's reach: a cell is grown
            // when the disc merely overlaps it, so its centroid can sit up to half a
            // cell diagonal outside the radius.
            if (action == VoidAction.Adding && stroke != null && stroke.Count > 0)
            {
                float reach = radius + 0.75f * Mathf.Max(level.GridCell, 0f);
                float reach2 = reach * reach;

                for (int k = 0; k < stroke.Count; k++)
                {
                    int tri = stroke[k];
                    if (tri < 0 || tri >= data.TriangleCapacity || !data.IsLive(tri)) continue;

                    int a = data.TV(tri, 0), b = data.TV(tri, 1), c = data.TV(tri, 2);
                    float cx = (data.VX(a) + data.VX(b) + data.VX(c)) / 3f;
                    float cz = (data.VZ(a) + data.VZ(b) + data.VZ(c)) / 3f;
                    float dx = cx - p.x, dz = cz - p.z;
                    if (dx * dx + dz * dz > reach2) continue;

                    AddTriangle(data.VertexPos(a), data.VertexPos(b), data.VertexPos(c), KindAdd);
                }
            }

            if (showGrow && level.GridCell > 0f)
            {
                // Same arguments GrowEdge passes, so the same cells.
                _growCorners.Clear();
                int cells = data.PreviewGrowDisc(p.x, p.z, radius, level.GridCell, p.y, _growCorners);

                for (int i = 0; i < cells; i++)
                {
                    Vector3 a = _growCorners[4 * i];
                    Vector3 b = _growCorners[4 * i + 1];
                    Vector3 c = _growCorners[4 * i + 2];
                    Vector3 d = _growCorners[4 * i + 3];
                    AddTriangle(a, b, c, KindAdd);
                    AddTriangle(a, c, d, KindAdd);
                }
            }

            _mesh.Clear();
            if (_tris.Count == 0) return;

            _mesh.indexFormat = _verts.Count > 60000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            _mesh.SetVertices(_verts);
            _mesh.SetColors(_colors);
            _mesh.SetTriangles(_tris, 0);
            _mesh.RecalculateBounds();
        }

        private readonly List<bool> _live = new(1024);

        /// <summary>Where vertex v will be once its hole is filled back in: where it
        /// is, if it carries live floor; at the aim height if it does not.</summary>
        private Vector3 Restored(VRMP.Floor.Geometry.FloorMeshData data, int v, float height)
        {
            Vector3 pos = data.VertexPos(v);
            if (v >= _live.Count || !_live[v]) pos.y = height;
            return pos;
        }

        private void AddTriangle(Vector3 a, Vector3 b, Vector3 c, byte kind)
        {
            a.y += _lift;
            b.y += _lift;
            c.y += _lift;

            int i = _verts.Count;
            _verts.Add(a);
            _verts.Add(b);
            _verts.Add(c);

            var col = new Color32(kind, 0, 0, 255);
            _colors.Add(col);
            _colors.Add(col);
            _colors.Add(col);

            // Culling is off in the shader, so the winding does not matter.
            _tris.Add(i);
            _tris.Add(i + 1);
            _tris.Add(i + 2);
        }

        /// <summary>
        /// The preview material from Resources. Loading it from there keeps it — and
        /// its shader — in the build with nothing in any scene referencing it. The
        /// fallback is loud for the reason FloorWireOverlay's is: a preview that
        /// silently fails to appear looks exactly like a tool with no preview.
        /// </summary>
        private static Material LoadMaterial()
        {
            var mat = Resources.Load<Material>(MaterialResource);
            if (mat != null) return mat;

            Debug.LogError($"[FloorVoidPreview] Material 'Resources/{MaterialResource}' " +
                           "not found. The Void tool will work, but without its preview, " +
                           "until Assets/Resources/FloorVoidPreview.mat exists.");

            var sh = Shader.Find("VRMP/FloorVoidPreview");
            if (sh == null) return null;
            return new Material(sh) { name = "FloorVoidPreview (fallback)", hideFlags = HideFlags.HideAndDontSave };
        }
    }
}
