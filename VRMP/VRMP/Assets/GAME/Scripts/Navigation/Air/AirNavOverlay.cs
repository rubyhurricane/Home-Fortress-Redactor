// AirNavOverlay.cs
// Draws the flying grid. Same technique as NavMeshOverlay — procedural instancing from a
// GraphicsBuffer, re-uploaded only when AirGrid.Version moves — and the SAME TWO SHADERS
// (VRMP/NavPoints, VRMP/NavLinks) with different colours on their own material instances.
// Reusing them means nothing new has to be added to Always Included Shaders, which is the
// one step this kind of overlay has already been lost to twice.
//
// WHAT IS DRAWN EVERYWHERE — only what reads at a glance:
//   floor  — a gap's floor, as a point (violet)
//   sky    — the same for a gap open to the sky. SAME COLOUR by default: two colours split
//            one floor into two grids at every roof edge, which read as "the grid breaks
//            here". Sky versus ceiling is what the height posts under the cursor show.
//   links  — ordinary links, on the floor like the ground grid's. Hairlines (4 mm at
//            0.1 m cells): at the ground grid's 12 mm the floor read as a carpet.
//            FOR A FLYER, NOT A WALKER: floors up to MaxClimb apart (a box, a sofa, a step)
//            are one continuous grid draped over the obstacle — see Classify. The walker's
//            step limit made every bit of furniture a break in the picture.
//   narrow — PASSAGES (Classify: Window or Level): through a hole in a wall, or between
//            floors further apart than a climb (onto a wall top, a roof). Drawn in mid-air
//            where the flyer will pass — the band's middle, but no more than _passageLift
//            above its bottom, so a pass over a wall shows just above the wall rather than
//            halfway to the sky. Pale, not the first version's yellow, which outshouted the
//            grid. Every _passageStride-th row only: a window ten rows wide drew ten rails.
//   upright — A WINDOW IS A BRIDGE. A rail floating at 1.4 m did not say where the flyer
//            gets onto it, so where a window passage meets the floor network a thin
//            upright drops from the rail to that floor point: up from the grid, across,
//            down again. Windows only — a pass onto a wall top would grow a fence along the
//            whole wall.
//   frame  — WHAT SAYS "WINDOW". The hole nodes of one opening are flooded into a single
//            rectangle, sill to lintel, drawn as a thin cyan frame in the wall — with the
//            camera-facing ribbon mode of NavLinks, since a flat ribbon standing in a wall is
//            edge-on to anyone looking at it. The frame the hand ray passes through (or ends
//            beside) lights up.
//
// POINTS ONLY WHERE THE FLOOR IS FLOWN. A node whose every link is in the air — one
// hugging a wall, or the window column sitting on its sill — is not drawn as a floor point.
// Along each wall those were a strip of lone dots; without them the floor grid stops where
// a flyer no longer fits. A node with no links at all still shows (red — the diagnostic).
//
// ⚠ "NARROWER THAN BOTH GAPS" WAS THE WRONG TEST. A link between two open-sky columns
// beside a roof edge is cut off at the roof by its own corridor, so it is "narrower" — and
// every such link along every roof edge was lifted into the air, leaving the floor grid
// with a hole exactly where the roof began. A band clipped from above is still a floor
// link. And a band lifted more than a climb above two gaps that share a floor is a node
// hugging a wall whose low corridor scrapes it — real, but not a passage; drawing it laid
// a line along every wall, so it is not drawn.
//
// WHAT IS DRAWN ONLY UNDER THE CURSOR — the height.
// The first version drew a second sheet of points under every ceiling, which read as "there
// is a grid up there" rather than "this is how high it can fly". Height is now shown only
// where the player is pointing: a vertical post per column up to the highest point the
// flyer's CENTRE can reach (the ceiling minus the flyer's own size, not the ceiling), with a
// cap marking that limit. Open sky gets a shorter pale post with no cap — "up from here,
// no limit". Everywhere else stays a clean floor picture.
//
// Posts are drawn with the LINK shader: a link from a point to the same point ε sideways and
// metres up. The shader builds the ribbon's width from cross(direction, up), which for an
// exactly vertical link is zero; the ε makes it a real vertical ribbon. Each post is two such
// ribbons at right angles, so it does not vanish when seen edge-on.

using UnityEngine;
using UnityEngine.Rendering;
using VRMP.Core;

namespace VRMP.Navigation
{
    public class AirNavOverlay : MonoBehaviour
    {
        // MUST match NavPoint / NavLink in the shaders — see NavMeshOverlay.
        private struct PointData
        {
            public Vector3 Position;
            public float Cost;
            public float Flags;
        }

        private struct LinkData
        {
            public Vector3 From;
            public Vector3 To;
        }

        private const int Stride = sizeof(float) * 5;
        private const int LinkStride = sizeof(float) * 6;

        // Static layer: rebuilt when the grid changes.
        private const int Floor = 0, Sky = 1, Cap = 2, PointKinds = 3;
        private const int Links = 0, Narrow = 1, Post = 2, SkyPost = 3, Upright = 4,
                          Frame = 5, FrameHot = 6, LinkKinds = 7;

        // ε sideways for vertical ribbons — see the header.
        private const float Eps = 0.001f;

        private enum LinkClass { Floor, Window, Level, Hidden }

        private struct Passage
        {
            public int Slot, Far, Dir;
            public float Y;
            public bool IsWindow;
        }

        /// <summary>One window: an axis-aligned rectangle in the wall the flyers cross.</summary>
        private struct WindowFrame
        {
            public int Axis;          // 0: crossed along X, frame in a YZ plane; 1: along Z
            public float Plane;       // the wall's X (axis 0) or Z (axis 1)
            public float Min, Max;    // extent along the wall
            public float Sill, Lintel;
        }

        [SerializeField] private float _lift = 0.02f;

        [Tooltip("A band whose bottom is this far above the lower floor is a passage " +
                 "(window, over a wall) and is drawn in mid-air.")]
        [SerializeField] private float _narrowMargin = 0.15f;

        [Tooltip("A passage is drawn at its band's middle, but at most this far above the " +
                 "band's bottom, metres.")]
        [SerializeField] private float _passageLift = 0.5f;

        [Tooltip("Draw every Nth row of a passage. Its last row always shows, so an opening " +
                 "one row wide never disappears.")]
        [Range(1, 4)]
        [SerializeField] private int _passageStride = 2;

        [Tooltip("How far around a window frame the hand ray still counts as pointing at it, " +
                 "metres.")]
        [SerializeField] private float _windowHoverPad = 0.15f;

        [Header("Sizes (fractions of a cell)")]
        [SerializeField] private float _pointScale = 0.20f;
        [SerializeField] private float _linkWidth = 0.04f;
        [SerializeField] private float _passageWidth = 0.06f;
        [SerializeField] private float _uprightWidth = 0.04f;
        [SerializeField] private float _frameWidth = 0.06f;
        [SerializeField] private float _frameHotWidth = 0.12f;

        [Header("Height under the cursor")]
        [Tooltip("Extra radius beyond the brush within which height posts are shown, metres.")]
        [SerializeField] private float _hoverExtraRadius = 0.25f;

        [Tooltip("Draw a post every Nth column. Caps are drawn on every column, so the limit " +
                 "still reads as a surface while the posts stay sparse.")]
        [Range(1, 4)]
        [SerializeField] private int _postStride = 3;

        [Tooltip("How tall the post over OPEN SKY is drawn, metres. Its real limit is the top " +
                 "of the fill volume, which is too far up to be a useful picture.")]
        [SerializeField] private float _skyPostHeight = 2.5f;

        [SerializeField] private Color _floorColor = new(0.70f, 0.45f, 1.00f, 0.55f);
        [SerializeField] private Color _skyColor = new(0.70f, 0.45f, 1.00f, 0.55f);
        [SerializeField] private Color _capColor = new(0.85f, 0.65f, 1.00f, 0.75f);
        [SerializeField] private Color _linkColor = new(0.70f, 0.45f, 1.00f, 0.30f);
        // Passages in a pale lavender, not the first version's yellow: the rails outshouted
        // the grid they belong to. What says "window" is the frame.
        [SerializeField] private Color _narrowColor = new(0.92f, 0.88f, 1.00f, 0.45f);
        [SerializeField] private Color _uprightColor = new(0.92f, 0.88f, 1.00f, 0.30f);
        [SerializeField] private Color _frameColor = new(0.40f, 0.85f, 1.00f, 0.55f);
        [SerializeField] private Color _frameHotColor = new(0.70f, 1.00f, 1.00f, 1.00f);
        [SerializeField] private Color _postColor = new(0.85f, 0.65f, 1.00f, 0.70f);
        [SerializeField] private Color _skyPostColor = new(0.55f, 0.90f, 1.00f, 0.45f);

        private readonly Material[] _pointMats = new Material[PointKinds];
        private readonly Material[] _linkMats = new Material[LinkKinds];
        private readonly GraphicsBuffer[] _pointBuffers = new GraphicsBuffer[PointKinds];
        private readonly GraphicsBuffer[] _linkBuffers = new GraphicsBuffer[LinkKinds];
        private readonly PointData[][] _pointCpu = new PointData[PointKinds][];
        private readonly LinkData[][] _linkCpu = new LinkData[LinkKinds][];
        private readonly int[] _pointCounts = new int[PointKinds];
        private readonly int[] _linkCounts = new int[LinkKinds];

        // Static-layer scratch: which nodes touch the floor network, which are holes in a
        // wall (and across which axis), and the passages collected until that is known.
        private bool[] _floorLinked;
        private bool[] _hole;
        private byte[] _holeAxis;
        private int[] _windowOf;
        private int[] _stack;
        private Passage[] _passages = new Passage[64];
        private int _passageCount;

        private WindowFrame[] _windows = new WindowFrame[8];
        private int _windowCount;
        private int _hoveredWindow = -1;

        // The flyer figures the last upload classified with — see Classify.
        private float _clearance;
        private float _maxClimb;

        private Mesh _quad;
        private int _uploadedVersion = -1;

        // What the hover layer was last built for.
        private int _hoverVersion = -1;
        private Vector3 _hoverAt;
        private float _hoverRadius = -1f;
        private bool _hoverShown;
        private bool _hoverCeiling;

        private static readonly int NavPointsId = Shader.PropertyToID("_NavPoints");
        private static readonly int NavLinksId = Shader.PropertyToID("_NavLinks");
        private static readonly int CellSizeId = Shader.PropertyToID("_VRMPNavCellSize");
        private static readonly int FaceCameraId = Shader.PropertyToID("_FaceCamera");

        public bool IsVisible { get; private set; }

        public void SetVisible(bool visible) => IsVisible = visible;

        public void Invalidate()
        {
            _uploadedVersion = -1;
            _hoverVersion = -1;
        }

        private void OnDisable() => ReleaseBuffers();

        private void OnDestroy()
        {
            ReleaseBuffers();
            if (_quad != null) Destroy(_quad);
            foreach (var m in _pointMats) if (m != null) Destroy(m);
            foreach (var m in _linkMats) if (m != null) Destroy(m);
        }

        private void LateUpdate()
        {
            if (!IsVisible) return;
            if (VRMP.Modes.DollhouseViewController.IsActive) return;

            var system = GameContext.Get<AirNavigationSystem>();
            var grid = system != null ? system.Grid : null;
            if (grid == null || grid.Count == 0) return;

            if (!EnsureResources()) return;

            if (grid.Version != _uploadedVersion) UploadStatic(system, grid);
            UpdateHover(system, grid);
            UpdateWindowHover();

            var bounds = grid.Bounds;
            bounds.Encapsulate(bounds.max + Vector3.up * _skyPostHeight);

            // Buffers are pivot-local (NavSpace); culling bounds must be world.
            bounds = NavSpace.BoundsToWorld(bounds);
            var toWorld = NavSpace.LocalToWorld;

            for (int k = 0; k < PointKinds; k++) Draw(_pointMats[k], NavPointsId, _pointBuffers[k], _pointCounts[k], grid, bounds, toWorld);
            for (int k = 0; k < LinkKinds; k++) Draw(_linkMats[k], NavLinksId, _linkBuffers[k], _linkCounts[k], grid, bounds, toWorld);
        }

        private void Draw(Material mat, int bufferId, GraphicsBuffer buffer, int count, AirGrid grid,
                          Bounds bounds, Matrix4x4 toWorld)
        {
            if (count == 0 || mat == null || buffer == null) return;

            mat.SetBuffer(bufferId, buffer);
            mat.SetFloat(CellSizeId, grid.CellSize);
            mat.SetMatrix(NavSpace.NavToWorldId, toWorld);
            Graphics.DrawMeshInstancedProcedural(_quad, 0, mat, bounds, count,
                null, ShadowCastingMode.Off, false, gameObject.layer);
        }

        // --- Static layer ---------------------------------------------------------------

        private void UploadStatic(AirNavigationSystem system, AirGrid grid)
        {
            int n = grid.Count;

            _clearance = system.GroundClearance;
            _maxClimb = system.MaxClimb;

            Reserve(Floor, n);
            Reserve(Sky, n);
            _pointCounts[Floor] = _pointCounts[Sky] = 0;
            _linkCounts[Links] = _linkCounts[Narrow] = _linkCounts[Upright] = 0;

            EnsureScratch(n);
            System.Array.Clear(_floorLinked, 0, n);
            _passageCount = 0;

            // 0. Holes in a wall: an enclosed gap with a linked neighbour whose floor is
            //    lower AND whose ceiling is higher — sill and lintel. A window column; also a
            //    door's lintel is not one (its floor is not raised), nor a table top (its
            //    ceiling is the room's).
            for (int slot = 0; slot < n; slot++)
            {
                _hole[slot] = false;
                _windowOf[slot] = -1;
                if ((grid.GetFlags(slot) & AirPointFlags.OpenSky) != 0) continue;

                float floor = grid.GetFloor(slot), ceil = grid.GetCeil(slot);
                for (int d = 0; d < 4 && !_hole[slot]; d++)
                for (int l = grid.FirstLink(slot, d); l >= 0; l = grid.NextLink(l))
                {
                    if (!grid.TryGetLink(slot, d, l, out _, out _, out int far)) continue;
                    if (grid.GetFloor(far) >= floor - _narrowMargin) continue;
                    if (grid.GetCeil(far) <= ceil + _narrowMargin) continue;

                    _hole[slot] = true;
                    _holeAxis[slot] = (byte)(d >> 1);
                    break;
                }
            }

            // 1. Links. Floor links are drawn at once; passages wait, because whether one
            //    gets uprights depends on its ends touching the floor network — known only
            //    once every floor link has been seen. +X and +Z only, so each link once.
            //    Counted first: a node may hold several links a side (AirGrid's Links), so
            //    "two per node" is no longer a bound, and AddLink drops what does not fit.
            int forward = 0;
            for (int slot = 0; slot < n; slot++)
            for (int d = 0; d < 4; d += 2)
            for (int l = grid.FirstLink(slot, d); l >= 0; l = grid.NextLink(l))
                forward++;
            ReserveLinks(Links, forward);

            for (int slot = 0; slot < n; slot++)
            {
                for (int d = 0; d < 4; d += 2)
                for (int l = grid.FirstLink(slot, d); l >= 0; l = grid.NextLink(l))
                {
                    if (!grid.TryGetLink(slot, d, l, out float lo, out float hi, out int far)) continue;

                    // Either end about to be removed (red, fading): no link to it.
                    if (((grid.GetFlags(slot) | grid.GetFlags(far)) & AirPointFlags.Doomed) != 0)
                        continue;

                    var kind = Classify(grid, slot, far, lo, hi);
                    if (kind == LinkClass.Hidden) continue;

                    if (kind == LinkClass.Floor)
                    {
                        AddLink(Links, grid.WorldOf(slot, grid.GetFloor(slot) + _lift),
                                       grid.WorldOf(far, grid.GetFloor(far) + _lift));
                        _floorLinked[slot] = _floorLinked[far] = true;
                        continue;
                    }

                    if (_passageCount == _passages.Length)
                        System.Array.Resize(ref _passages, _passages.Length * 2);

                    _passages[_passageCount++] = new Passage
                    {
                        Slot = slot,
                        Far = far,
                        Dir = d,
                        Y = Mathf.Min((lo + hi) * 0.5f, lo + _passageLift),
                        IsWindow = kind == LinkClass.Window,
                    };
                }
            }

            // 2. Points — only where the floor is flown, plus the linkless (see the header).
            for (int slot = 0; slot < n; slot++)
            {
                var flags = grid.GetFlags(slot);

                // A doomed node is ALWAYS drawn: it is red precisely so the player sees it
                // go, and with its links suppressed above it would otherwise be skipped
                // here as "linked but not floor-linked" and vanish without the red.
                if ((flags & AirPointFlags.Doomed) == 0 &&
                    !_floorLinked[slot] && HasAnyLink(grid, slot)) continue;

                bool sky = (flags & AirPointFlags.OpenSky) != 0;

                // The shader reads bit 0 as Passable, which AirPointFlags shares.
                AddPoint(sky ? Sky : Floor, grid.WorldOf(slot, grid.GetFloor(slot) + _lift),
                         grid.GetCost(slot), (byte)flags);
            }

            // 3. Passages: a rail per shown row, and for a window an upright down to the
            //    floor at each end that touches it.
            ReserveLinks(Narrow, _passageCount);
            ReserveLinks(Upright, _passageCount * 4);

            for (int i = 0; i < _passageCount; i++)
            {
                var p = _passages[i];
                if (!RowShown(grid, p)) continue;

                AddLink(Narrow, grid.WorldOf(p.Slot, p.Y), grid.WorldOf(p.Far, p.Y));

                if (!p.IsWindow) continue;
                AddUpright(grid, p.Slot, p.Y);
                AddUpright(grid, p.Far, p.Y);
            }

            // 4. Windows: neighbouring holes crossed the same way are one opening.
            CollectWindows(grid, n);

            Upload(Floor);
            Upload(Sky);
            UploadLinks(Links);
            UploadLinks(Narrow);
            UploadLinks(Upright);
            BuildFrames();

            _uploadedVersion = grid.Version;
            _hoverVersion = -1;
        }

        private void EnsureScratch(int n)
        {
            if (_floorLinked != null && _floorLinked.Length >= n) return;

            int size = Mathf.NextPowerOfTwo(Mathf.Max(n, 256));
            _floorLinked = new bool[size];
            _hole = new bool[size];
            _holeAxis = new byte[size];
            _windowOf = new int[size];
            _stack = new int[size];
        }

        /// <summary>
        /// What a link is, to a FLYER rather than a walker:
        ///   Window — it touches a hole in a wall, or it squeezes through one (its band is
        ///            closed above and starts well over the floors);
        ///   Level  — it joins floors further apart than the flyer's climb: onto a wall top,
        ///            a roof;
        ///   Hidden — two floors within a climb of each other that only connect far above
        ///            both: a node hugging a wall whose low corridor scrapes it;
        ///   Floor  — everything else, however far its band starts above the floor. A box,
        ///            a sofa, a step is flown OVER at cruising height, so the grid simply
        ///            continues across it — the walker's step limit does not apply.
        /// </summary>
        private LinkClass Classify(AirGrid grid, int a, int b, float lo, float hi)
        {
            if (_hole[a] || _hole[b]) return LinkClass.Window;

            float fa = grid.GetFloor(a), fb = grid.GetFloor(b);
            float rise = lo - (Mathf.Max(fa, fb) + _clearance);
            bool closedAbove = hi < Mathf.Min(grid.GetCeil(a), grid.GetCeil(b)) - _narrowMargin;

            if (closedAbove && rise > _narrowMargin) return LinkClass.Window;
            if (Mathf.Abs(fa - fb) > _maxClimb) return LinkClass.Level;
            if (rise > _maxClimb) return LinkClass.Hidden;
            return LinkClass.Floor;
        }

        private static bool HasAnyLink(AirGrid grid, int slot)
        {
            for (int d = 0; d < 4; d++)
                if (grid.HasLink(slot, d)) return true;
            return false;
        }

        /// <summary>
        /// Every _passageStride-th row of a passage, counted across it (Z for an X-going
        /// passage). The row whose next row holds no passage here always shows, so an
        /// opening one row wide is never dropped.
        /// </summary>
        private bool RowShown(AirGrid grid, in Passage p)
        {
            int stride = Mathf.Max(1, _passageStride);
            if (stride == 1) return true;

            var c = grid.GetCell(p.Slot);
            bool alongX = p.Dir == AirGrid.PosX;
            int row = alongX ? c.Z : c.X;
            if (((row % stride) + stride) % stride == 0) return true;

            int nx = c.X + (alongX ? 0 : 1);
            int nz = c.Z + (alongX ? 1 : 0);
            if (!grid.TryFindByAltitude(nx, nz, p.Y, 0f, out int next)) return true;

            // Shown unless the next row carries a passage of its own here.
            for (int l = grid.FirstLink(next, p.Dir); l >= 0; l = grid.NextLink(l))
            {
                if (!grid.TryGetLink(next, p.Dir, l, out float lo, out float hi, out int far)) continue;

                var kind = Classify(grid, next, far, lo, hi);
                if (kind == LinkClass.Window || kind == LinkClass.Level) return false;
            }

            return true;
        }

        /// <summary>A thin upright from a floor node up to the rail above it — two ribbons
        /// at right angles, as the height posts are.</summary>
        private void AddUpright(AirGrid grid, int slot, float y)
        {
            if (!_floorLinked[slot]) return;

            float floor = grid.GetFloor(slot);
            if (y <= floor + _lift) return;

            var bottom = grid.WorldOf(slot, floor + _lift);
            var top = grid.WorldOf(slot, y);
            AddLink(Upright, bottom, top + new Vector3(Eps, 0f, 0f));
            AddLink(Upright, bottom, top + new Vector3(0f, 0f, Eps));
        }

        // --- Windows --------------------------------------------------------------------

        /// <summary>
        /// Flood the hole nodes into openings: neighbours (any of the four) that are holes
        /// crossed along the same axis and share height. Each opening becomes one rectangle
        /// — along the wall from its first to its last column, sill to lintel — drawn at the
        /// mean wall position, so a wall two columns thick still gets one frame.
        /// ⚠ Axis-aligned: in a wall at 45° the rectangle spans the diagonal's box.
        /// </summary>
        private void CollectWindows(AirGrid grid, int n)
        {
            _windowCount = 0;
            float cell = grid.CellSize;

            for (int seed = 0; seed < n; seed++)
            {
                if (!_hole[seed] || _windowOf[seed] >= 0) continue;

                int id = _windowCount;
                int axis = _holeAxis[seed];
                var w = new WindowFrame
                {
                    Axis = axis,
                    Min = float.MaxValue, Max = float.MinValue,
                    Sill = float.MaxValue, Lintel = float.MinValue,
                };
                float planeSum = 0f;
                int members = 0, top = 0;

                _windowOf[seed] = id;
                _stack[top++] = seed;

                while (top > 0)
                {
                    int s = _stack[--top];
                    var c = grid.GetCell(s);
                    float floor = grid.GetFloor(s), ceil = grid.GetCeil(s);

                    int alongIndex = axis == 0 ? c.Z : c.X;
                    int crossIndex = axis == 0 ? c.X : c.Z;
                    w.Min = Mathf.Min(w.Min, alongIndex * cell);
                    w.Max = Mathf.Max(w.Max, (alongIndex + 1) * cell);
                    w.Sill = Mathf.Min(w.Sill, floor);
                    w.Lintel = Mathf.Max(w.Lintel, ceil);
                    planeSum += (crossIndex + 0.5f) * cell;
                    members++;

                    float mid = (floor + ceil) * 0.5f;
                    for (int d = 0; d < 4; d++)
                    {
                        if (!grid.TryFindByAltitude(c.X + AirGrid.DirX[d], c.Z + AirGrid.DirZ[d], mid, 0f, out int nb))
                            continue;
                        if (!_hole[nb] || _windowOf[nb] >= 0 || _holeAxis[nb] != axis) continue;

                        _windowOf[nb] = id;
                        _stack[top++] = nb;
                    }
                }

                w.Plane = planeSum / members;

                if (_windowCount == _windows.Length)
                    System.Array.Resize(ref _windows, _windows.Length * 2);
                _windows[_windowCount++] = w;
            }

            if (_hoveredWindow >= _windowCount) _hoveredWindow = -1;
        }

        /// <summary>The frames — the hovered one bright, the rest quiet. Rebuilt when the
        /// grid or the hovered window changes; four lines a window.</summary>
        private void BuildFrames()
        {
            ReserveLinks(Frame, Mathf.Max(4, _windowCount * 4));
            ReserveLinks(FrameHot, 4);
            _linkCounts[Frame] = _linkCounts[FrameHot] = 0;

            for (int i = 0; i < _windowCount; i++)
            {
                var w = _windows[i];
                int kind = i == _hoveredWindow ? FrameHot : Frame;

                var bl = FramePoint(w, w.Min, w.Sill);
                var br = FramePoint(w, w.Max, w.Sill);
                var tl = FramePoint(w, w.Min, w.Lintel);
                var tr = FramePoint(w, w.Max, w.Lintel);

                AddLink(kind, bl, br);
                AddLink(kind, tl, tr);
                AddLink(kind, bl, tl);
                AddLink(kind, br, tr);
            }

            UploadLinks(Frame);
            UploadLinks(FrameHot);
        }

        private static Vector3 FramePoint(in WindowFrame w, float along, float y) =>
            w.Axis == 0 ? new Vector3(w.Plane, y, along) : new Vector3(along, y, w.Plane);

        /// <summary>
        /// Which window the hand ray passes through — or ends on the wall right beside, the
        /// pad's worth — this frame. The nearest along the ray wins. Cheap: a plane test per
        /// window, and the frames are rebuilt only when the answer changes.
        /// </summary>
        private void UpdateWindowHover()
        {
            int hovered = -1;
            var ctrl = GameContext.Get<NavigationController>();

            if (_windowCount > 0 && ctrl != null && ctrl.ModeActive && ctrl.CurrentLayer == NavLayer.Air)
            {
                var hand = VRMP.Build.HandRay.Transform(ctrl.ToolHand);
                if (hand != null)
                {
                    // Windows are in pivot space, like the grid (NavSpace).
                    var origin = NavSpace.ToLocal(hand.position);
                    var dir = NavSpace.DirToLocal(hand.forward);

                    // Up to where the ray actually stops (the wall beside the window sits a
                    // half-wall in front of the frame's plane — hence the pad).
                    float reach = (ctrl.HasBrushPoint
                        ? Vector3.Distance(hand.position, ctrl.BrushWorldPoint)
                        : ctrl.RayDistance) / NavSpace.Scale;
                    float best = float.MaxValue;

                    for (int i = 0; i < _windowCount; i++)
                    {
                        var w = _windows[i];
                        float d = w.Axis == 0 ? dir.x : dir.z;
                        if (Mathf.Abs(d) < 1e-4f) continue;

                        float t = (w.Plane - (w.Axis == 0 ? origin.x : origin.z)) / d;
                        if (t < 0f || t > reach + _windowHoverPad || t >= best) continue;

                        var p = origin + dir * t;
                        float along = w.Axis == 0 ? p.z : p.x;
                        if (along < w.Min - _windowHoverPad || along > w.Max + _windowHoverPad) continue;
                        if (p.y < w.Sill - _windowHoverPad || p.y > w.Lintel + _windowHoverPad) continue;

                        best = t;
                        hovered = i;
                    }
                }
            }

            if (hovered == _hoveredWindow) return;
            _hoveredWindow = hovered;
            BuildFrames();
        }

        // --- Hover layer ----------------------------------------------------------------

        /// <summary>
        /// Height posts and caps around the brush. Rebuilt only when the aim moves by half a
        /// cell, the radius changes or the grid changes — a few hundred entries at most.
        /// </summary>
        private void UpdateHover(AirNavigationSystem system, AirGrid grid)
        {
            var ctrl = GameContext.Get<NavigationController>();
            bool show = ctrl != null && ctrl.CurrentLayer == NavLayer.Air && ctrl.HasBrushPoint;

            if (!show)
            {
                if (_hoverShown)
                {
                    _hoverShown = false;
                    _pointCounts[Cap] = _linkCounts[Post] = _linkCounts[SkyPost] = 0;
                }
                return;
            }

            float radius = ctrl.BrushRadius + _hoverExtraRadius;
            var at = NavSpace.ToLocal(ctrl.BrushWorldPoint);   // grid = pivot space

            bool ceilingSide = ctrl.BrushOnCeiling;

            if (_hoverShown && _hoverVersion == grid.Version &&
                Mathf.Approximately(radius, _hoverRadius) && _hoverCeiling == ceilingSide &&
                (at - _hoverAt).sqrMagnitude < grid.CellSize * grid.CellSize * 0.25f)
                return;

            _hoverShown = true;
            _hoverVersion = grid.Version;
            _hoverRadius = radius;
            _hoverAt = at;
            _hoverCeiling = ceilingSide;

            float cell = grid.CellSize;
            int half = Mathf.CeilToInt(radius / cell);
            int cx = Mathf.FloorToInt(at.x / cell);
            int cz = Mathf.FloorToInt(at.z / cell);
            int side = half * 2 + 1;

            Reserve(Cap, side * side);
            ReserveLinks(Post, side * side * 2);
            ReserveLinks(SkyPost, side * side * 2);
            _pointCounts[Cap] = _linkCounts[Post] = _linkCounts[SkyPost] = 0;

            // The flyer's centre stops a full flyer-size below the ceiling — the margin the
            // player asked to see, and the same order as the skin + radius the links use.
            float margin = system.AgentSize;

            for (int dz = -half; dz <= half; dz++)
            for (int dx = -half; dx <= half; dx++)
            {
                int x = cx + dx, z = cz + dz;
                float ox = (x + 0.5f) * cell - at.x, oz = (z + 0.5f) * cell - at.z;
                if (ox * ox + oz * oz > radius * radius) continue;

                // The gap the player is pointing at, not every gap in the column — pointing
                // at the floor must not light up the roof above it. The same match the brush
                // paints with (AirGrid.AimScore): TryFindByAltitude stood these posts on the
                // FIRST floor while the player aimed at the second.
                if (!grid.TryFindAimed(x, z, at.y, ceilingSide, 0.35f, out int slot)) continue;

                float floor = grid.GetFloor(slot);
                bool sky = (grid.GetFlags(slot) & AirPointFlags.OpenSky) != 0;
                float top = sky ? floor + _skyPostHeight : grid.GetCeil(slot) - margin;
                if (top <= floor + _lift) continue;

                var bottom = grid.WorldOf(slot, floor + _lift);
                var peak = grid.WorldOf(slot, top);

                if (!sky) AddPoint(Cap, peak, grid.GetCost(slot), (byte)grid.GetFlags(slot));

                bool onStride = ((x % _postStride) + _postStride) % _postStride == 0 &&
                                ((z % _postStride) + _postStride) % _postStride == 0;
                if (!onStride) continue;

                int kind = sky ? SkyPost : Post;
                AddLink(kind, bottom, peak + new Vector3(Eps, 0f, 0f));
                AddLink(kind, bottom, peak + new Vector3(0f, 0f, Eps));
            }

            Upload(Cap);
            UploadLinks(Post);
            UploadLinks(SkyPost);
        }

        // --- Buffers --------------------------------------------------------------------

        private void Reserve(int kind, int n)
        {
            if (_pointCpu[kind] == null || _pointCpu[kind].Length < n)
                _pointCpu[kind] = new PointData[Mathf.NextPowerOfTwo(Mathf.Max(n, 256))];
        }

        private void ReserveLinks(int kind, int n)
        {
            if (_linkCpu[kind] == null || _linkCpu[kind].Length < n)
                _linkCpu[kind] = new LinkData[Mathf.NextPowerOfTwo(Mathf.Max(n, 256))];
        }

        private void AddPoint(int kind, Vector3 at, float cost, float flags)
        {
            var arr = _pointCpu[kind];
            if (_pointCounts[kind] >= arr.Length) return;

            ref var p = ref arr[_pointCounts[kind]++];
            p.Position = at;
            p.Cost = cost;
            p.Flags = flags;
        }

        private void AddLink(int kind, Vector3 from, Vector3 to)
        {
            var arr = _linkCpu[kind];
            if (_linkCounts[kind] >= arr.Length) return;

            arr[_linkCounts[kind]].From = from;
            arr[_linkCounts[kind]].To = to;
            _linkCounts[kind]++;
        }

        private void Upload(int kind)
        {
            if (_pointCounts[kind] == 0) return;
            _pointBuffers[kind] = EnsureBuffer(_pointBuffers[kind], _pointCounts[kind], Stride);
            _pointBuffers[kind].SetData(_pointCpu[kind], 0, 0, _pointCounts[kind]);
        }

        private void UploadLinks(int kind)
        {
            if (_linkCounts[kind] == 0) return;
            _linkBuffers[kind] = EnsureBuffer(_linkBuffers[kind], _linkCounts[kind], LinkStride);
            _linkBuffers[kind].SetData(_linkCpu[kind], 0, 0, _linkCounts[kind]);
        }

        // --- Resources ------------------------------------------------------------------

        private bool EnsureResources()
        {
            if (_quad == null) _quad = BuildQuad();

            if (_pointMats[Floor] == null)
            {
                _pointMats[Floor] = MakePointMaterial(_floorColor, _pointScale, "AirNav Floor");
                _pointMats[Sky] = MakePointMaterial(_skyColor, _pointScale, "AirNav Sky");
                // Near-full cells, so the caps read as a patch of "ceiling for the flyer".
                _pointMats[Cap] = MakePointMaterial(_capColor, 0.8f, "AirNav Cap");
                _linkMats[Links] = MakeLinkMaterial(_linkColor, _linkWidth, "AirNav Links");
                _linkMats[Narrow] = MakeLinkMaterial(_narrowColor, _passageWidth, "AirNav Narrow");
                _linkMats[Upright] = MakeLinkMaterial(_uprightColor, _uprightWidth, "AirNav Upright");
                // Frames stand in a wall: camera-facing ribbons, or they vanish edge-on.
                _linkMats[Frame] = MakeLinkMaterial(_frameColor, _frameWidth, "AirNav Frame");
                _linkMats[FrameHot] = MakeLinkMaterial(_frameHotColor, _frameHotWidth, "AirNav Frame (hover)");
                if (_linkMats[Frame] != null) _linkMats[Frame].SetFloat(FaceCameraId, 1f);
                if (_linkMats[FrameHot] != null) _linkMats[FrameHot].SetFloat(FaceCameraId, 1f);
                // A third of the first version's 0.18: thick posts walled the view in.
                _linkMats[Post] = MakeLinkMaterial(_postColor, 0.06f, "AirNav Post");
                _linkMats[SkyPost] = MakeLinkMaterial(_skyPostColor, 0.06f, "AirNav Sky Post");
            }

            return _pointMats[Floor] != null;
        }

        private static Material MakePointMaterial(Color normal, float scale, string name)
        {
            var m = MakeMaterial("VRMP/NavPoints", name);
            if (m == null) return null;
            m.SetColor("_NormalColor", normal);
            m.SetFloat("_PointScale", scale);
            return m;
        }

        private static Material MakeLinkMaterial(Color color, float width, string name)
        {
            var m = MakeMaterial("VRMP/NavLinks", name);
            if (m == null) return null;
            m.SetColor("_LinkColor", color);
            m.SetFloat("_LinkWidth", width);
            return m;
        }

        private static Material MakeMaterial(string shaderName, string materialName)
        {
            // Not referenced by any scene — NavShaderRegistrar keeps both in Always
            // Included Shaders. See NavMeshOverlay.MakeMaterial.
            var sh = Shader.Find(shaderName);
            if (sh == null)
            {
                Debug.LogError($"[AirNavOverlay] Shader '{shaderName}' not found — add it to " +
                               "Always Included Shaders. The flying grid will be invisible.");
                return null;
            }

            return new Material(sh) { name = materialName, hideFlags = HideFlags.HideAndDontSave };
        }

        private static GraphicsBuffer EnsureBuffer(GraphicsBuffer buffer, int count, int stride)
        {
            if (buffer != null && buffer.count >= count) return buffer;

            buffer?.Release();
            return new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                                      Mathf.NextPowerOfTwo(Mathf.Max(count, 256)), stride);
        }

        private void ReleaseBuffers()
        {
            for (int k = 0; k < PointKinds; k++)
            {
                _pointBuffers[k]?.Release();
                _pointBuffers[k] = null;
                _pointCounts[k] = 0;
            }

            for (int k = 0; k < LinkKinds; k++)
            {
                _linkBuffers[k]?.Release();
                _linkBuffers[k] = null;
                _linkCounts[k] = 0;
            }

            _uploadedVersion = -1;
            _hoverVersion = -1;
            _hoverShown = false;
        }

        private static Mesh BuildQuad()
        {
            var m = new Mesh { name = "AirNav Quad", hideFlags = HideFlags.HideAndDontSave };
            m.SetVertices(new[]
            {
                new Vector3(-0.5f, 0f, -0.5f),
                new Vector3( 0.5f, 0f, -0.5f),
                new Vector3(-0.5f, 0f,  0.5f),
                new Vector3( 0.5f, 0f,  0.5f),
            });
            m.SetTriangles(new[] { 0, 2, 1, 1, 2, 3 }, 0, calculateBounds: false);
            m.bounds = new Bounds(Vector3.zero, Vector3.one * 10000f);
            return m;
        }
    }
}
