// CeilingController.cs
// Drives ceiling drawing and editing while InteractionMode.Ceiling is active. Modelled
// closely on FloorController — the same lifecycle, for the same reasons.
//
// EXCLUSIVITY IS FREE. Roughly ten systems (BuildManager, GrabHand, SelectionController,
// ResizeController, OpeningController, ParallelepipedBuilder, GroupController,
// SelectionManipulator, CancelOrDeleteController) already bail out when
// Current != InteractionMode.Main. Adding a mode is enough to stop all building and
// editing; none of those files needed touching. It also means the Secondary (B/Y) button
// is entirely ours in this mode, since CancelOrDeleteController returns on that check
// before it looks at anything else.
//
// TWO ANTI-BLEED GUARDS, BOTH MANDATORY (copied from FloorController / RoomPositioner):
//  _armTriggerEdges  — on the first active frame, adopt the CURRENT trigger state as the
//                      baseline. Without it, the still-held trigger that clicked the
//                      "Стеля" button reads as a fresh press and drops a contour point
//                      the instant the mode opens.
//  InputGate.Blocked — same idea for the 0.2 s lockout a menu click raises. Note it still
//                      updates _prev*, so a held trigger is consumed rather than firing
//                      when the gate opens.
//
// The inactive branch of Update is the exit handler: there is no OnModeExited, so all
// transient state is reset there and the guards re-armed.
//
// THE CONTROLS:
//   trigger on a wall-top bead  — add that point to the contour
//   A / X                       — BUILD the mesh from the contour so far
//   B / Y                       — cancel the contour, or delete the panel under the ray
//   trigger held on a vertex    — drag it up and down (no contour in progress)
//                                 ⚠ SWITCHED OFF for now — see VertexDragEnabled.
//
// While the mode is active, every built panel also shows its triangulation as a wire
// (CeilingSurfaceWire), the way the floor mode shows the floor's.
//
// A IS WHAT BUILDS, and closing by tapping the first bead again is deliberately gone. At
// a room corner two walls each put a bead at (almost) the same place, so "tap the first
// point" is a shot the player cannot reliably take — the beads overlap on screen and
// which one the ray finds is luck. See the merge note in HandleTrigger.
//
// Dragging is not a separate state flag: a held trigger that started on a vertex IS the
// drag, and releasing ends it.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Build;
using VRMP.Build.Parallelepiped;
using VRMP.Build.Pin;
using VRMP.Ceiling.Commands;
using VRMP.Core;
using VRMP.Core.Undo;
using VRMP.DebugTools;
using VRMP.Modes;
using VRMP.Net;

namespace VRMP.Ceiling
{
    [DisallowMultipleComponent]
    public class CeilingController : MonoBehaviour
    {
        [Header("Input")]
        [SerializeField] private ControllerInputListener _leftListener;
        [SerializeField] private ControllerInputListener _rightListener;
        [SerializeField] private HandSide _toolHand = HandSide.Right;
        [SerializeField] private float _triggerThreshold = 0.5f;

        [Header("Aiming")]
        [Tooltip("Layers the tool ray can hit: walls (to find their tops), the ceiling " +
                 "panels themselves, and the markers. Defaults to layer 6 " +
                 "(FromHendsRay), which is where every block and wall prefab in this " +
                 "project actually lives — the same value _deleteMask and _wallMask " +
                 "carry in the scene. Set it EXPLICITLY in the inspector; a ~0 default " +
                 "has sent objects flying before, because runtime-spawned children end " +
                 "up in the mask.")]
        // 64 = layer 6 only. NOT 1 (layer 0/Default): nothing the player builds is on
        // layer 0, so a Default mask makes the whole mode silently inert — the beads
        // never appear and every trigger press finds nothing.
        //
        // The runtime markers ARE on layer 0 (CreatePrimitive puts them there, exactly as
        // PinController's do), so CeilingMarkers.Raycast is passed this mask OR layer 0 —
        // see MarkerMask. Widening this field instead would let the wall ray hit them.
        [SerializeField] private LayerMask _aimMask = 1 << 6;
        [SerializeField] private float _rayDistance = 20f;

        [Header("Markers")]
        [SerializeField] private float _markerScale = 0.06f;
        [Tooltip("Extra collider size vs the visual, so markers are easy to hover.")]
        [SerializeField] private float _markerColliderScale = 1.6f;
        [Tooltip("Only show wall tops within this distance of the player. Keeps a big " +
                 "room from filling with beads. Zero or less shows all of them.")]
        [SerializeField] private float _markerRange = 12f;

        [Tooltip("Wall tops closer together than this are ONE point. At a room corner two " +
                 "walls each contribute a top point millimetres apart (three at a " +
                 "T-junction), and taking them literally gives the ceiling a sliver " +
                 "triangle per corner. Leave NEGATIVE to use the default (12 cm): wider " +
                 "than any joint gap the save/load weld leaves, far narrower than a real " +
                 "room corner.")]
        // -1 means "not set", exactly as PinController._minPointSeparation does and for
        // the same reason: a field ADDED to a component already serialized into a scene
        // deserializes to the TYPE's default (0 for a float), NOT to this initializer —
        // initializers run only when the component is first added. This field was added
        // after the scene was authored, so it came up as 0, which reads as "merge nothing"
        // and silently disabled merging altogether. A negative sentinel cannot be confused
        // with a value a designer actually chose, including a deliberate 0.
        [SerializeField] private float _mergeDistance = -1f;

        /// <summary>Merge radius to use, falling back to the default when unset.</summary>
        private float MergeDistance => _mergeDistance < 0f ? DefaultMergeDistance : _mergeDistance;

        private const float DefaultMergeDistance = 0.12f;

        [Tooltip("Beads closer together than this fraction of a bead's RADIUS are shown " +
                 "as ONE bead. Leave NEGATIVE for the default (0.5 = half a radius).")]
        // -1 sentinel, same reason as _mergeDistance: added after the scene was saved.
        [SerializeField] private float _beadMergeFraction = -1f;

        /// <summary>World distance under which two beads become one: a fraction of the
        /// bead's radius (_markerScale is its diameter).</summary>
        private float BeadMergeDistance =>
            (_beadMergeFraction < 0f ? 0.5f : _beadMergeFraction) * _markerScale * 0.5f;

        [Tooltip("How much bigger the bead under the ray is drawn (> 1); the growth is " +
                 "the hover rim. Leave NEGATIVE for the default (1.3, as in the PIN mode).")]
        // -1 sentinel: added after the scene was saved.
        [SerializeField] private float _hoverGrow = -1f;

        private float HoverGrow => _hoverGrow < 0f ? 1.3f : Mathf.Max(1f, _hoverGrow);

        // THE PIN MODE'S LOOK (MarkerLook): colour = state only, hover = rim + growth.
        [Header("Materials")]
        [Tooltip("Colour (_BaseColor) of a bead NOT in the contour.")]
        [SerializeField] private Material _pointMaterial;
        [Tooltip("Colour (_BaseColor) of the HOVER RIM on the bead under the ray. Hover is " +
                 "a rim, not a colour of its own, so a chosen bead still reads as chosen.")]
        [SerializeField] private Material _hoverMaterial;
        [Tooltip("Colour (_BaseColor) of a bead already IN the contour.")]
        [SerializeField] private Material _chosenMaterial;

        private MarkerLook _look;

        /// <summary>
        /// Dragging a built panel's vertex up and down. SWITCHED OFF 2026-11-05 at the
        /// player's request — it may come back, so the code (HandleDrag, EndDrag,
        /// CeilingVertexHeightCommand and the fields below) is kept whole: flip this to
        /// turn it on again, and restore Step 4 of the [ Ceiling Hint ] panel, the
        /// "Точка / вершина" hint in ControlHints and the README_Controls row with it.
        ///
        /// Off, it gates the panel-vertex BEADS too, not just the drag. Those beads
        /// displace the wall-top bead at the same spot (DropWallTopAt), and with no drag
        /// a press on them does nothing — so a new contour could not start from a corner
        /// an existing panel already uses.
        ///
        /// static readonly rather than const, so the gated code does not trip CS0162.
        /// </summary>
        private static readonly bool VertexDragEnabled = false;

        [Header("Vertex drag")]
        [Tooltip("Metres of vertical movement per metre the hand moves. 1 = direct.")]
        [SerializeField] private float _dragGain = 1f;
        [SerializeField] private float _minOffsetY = -3f;
        [SerializeField] private float _maxOffsetY = 3f;

        /// <summary>
        /// The mask the MARKER raycast uses: whatever the aim mask covers, plus layer 0.
        ///
        /// GameObject.CreatePrimitive puts the beads on layer 0 (Default) and nothing
        /// moves them — PinController's markers work the same way, and get away with it
        /// only because its _mask defaults to ~0. Passing the wall mask here instead
        /// would mean the beads are drawn, and are colliders, and are never hit: the
        /// contour could not be started at all, with no error anywhere to say why.
        ///
        /// Kept separate from _aimMask rather than folded into it, so the wall ray does
        /// not start hitting layer-0 scenery.
        /// </summary>
        private LayerMask MarkerMask => _aimMask | 1;

        /// <summary>True while the mode is active.</summary>
        public bool ModeActive { get; private set; }

        /// <summary>How many points the contour in progress has. 0 = not drawing.</summary>
        public int ContourCount => _contour.Count;

        // --- Contour in progress -----------------------------------------------------
        private readonly List<CeilingAnchor> _contour = new();

        // What the markers shown this frame refer to. Parallel to the marker pool, so a
        // marker index found by the raycast maps straight back to a meaning.
        private readonly List<MarkerRef> _markerRefs = new();

        private readonly struct MarkerRef
        {
            public readonly WallTag Wall;        // null for a ceiling vertex
            public readonly int Corner;
            public readonly CeilingSurface Surface;   // null for a wall top
            public readonly int VertexIndex;

            public MarkerRef(WallTag wall, int corner)
            {
                Wall = wall; Corner = corner; Surface = null; VertexIndex = -1;
            }

            public MarkerRef(CeilingSurface surface, int vertexIndex)
            {
                Wall = null; Corner = -1; Surface = surface; VertexIndex = vertexIndex;
            }

            public bool IsWallTop => Wall != null;
        }

        private CeilingMarkers _markers;

        // The live outline of the contour being drawn. Self-creating, like the markers.
        private CeilingPreview _preview;

        // The wire of every panel already built. Self-creating, like the preview.
        private CeilingSurfaceWire _wire;

        // Reused so the per-frame preview update allocates nothing.
        private readonly List<Vector3> _previewPoints = new();

        // --- Vertex drag -------------------------------------------------------------
        private CeilingSurface _dragSurface;
        private int _dragIndex = -1;
        private Vector3 _dragStartOffset;
        private float _dragStartHandY;

        // --- Input edges -------------------------------------------------------------
        private bool _prevTrigger, _prevSecondary, _prevPrimary;
        private bool _armTriggerEdges = true;

        private void OnEnable() => GameContext.Register(this);
        private void OnDisable() => GameContext.Unregister(this);

        private void Awake()
        {
            _look = new MarkerLook(_pointMaterial, _chosenMaterial, _hoverMaterial, HoverGrow, "Ceiling");
            _markers = new CeilingMarkers(_markerScale, _markerColliderScale, _look);

            // On this object rather than a child of its own: CeilingPreview builds its
            // own child, and its transform must be identity in world space — this
            // controller lives on the rig's script holder, which is not.
            _preview = gameObject.AddComponent<CeilingPreview>();

            // Same reasoning as the preview: its own child, identity in world space.
            _wire = gameObject.AddComponent<CeilingSurfaceWire>();
        }

        private void OnDestroy()
        {
            _markers?.Dispose();
            _look?.Dispose();
        }

        private void Update()
        {
            ResolveRefs();

            var mgr = GameContext.Get<InteractionModeManager>();
            var system = GameContext.Get<CeilingSystem>();

            bool active = mgr != null
                       && mgr.Current == InteractionMode.Ceiling
                       && system != null
                       && ToolListener() != null
                       && HandRay.Transform(_toolHand) != null;

            if (!active)
            {
                // The inactive branch IS the exit handler — see the file header.
                if (ModeActive) CancelContour();

                _markers.HideAll();
                _markerRefs.Clear();
                HighlightSurface(null);   // or a panel stays lit after leaving the mode
                _preview?.Hide();
                _wire?.Hide();
                _lastAimReport = null;    // re-arm the diagnostic for the next entry
                EndDrag(commit: false);

                ModeActive = false;
                _armTriggerEdges = true;
                _prevTrigger = _prevSecondary = _prevPrimary = false;
                return;
            }

            // ENTERING THE MODE DROPS WHATEVER MAIN HAD SELECTED. The selection survives a
            // mode change by itself (SelectionController only stops making new ones outside
            // Main), so a wall or a ceiling picked in Main stayed lit in the selected colour
            // the whole time the player was drawing ceilings — reading as "this is what
            // you are editing" when nothing here acts on it. Same call B's "leave edit"
            // and the group tool use.
            if (!ModeActive) GameContext.Get<SelectionController>()?.ClearSelection();

            ModeActive = true;

            // The built panels' wire, from the very first active frame and whatever the
            // ray or the input gate is doing — it shows what exists, not what is aimed at.
            _wire?.Show(system);

            var tool = ToolListener();
            bool trigger = tool.Trigger >= _triggerThreshold;
            bool secondary = tool.SecondaryButton;
            bool primary = tool.PrimaryButton;   // A / X — builds the mesh

            // First active frame: adopt the current state as the baseline instead of
            // firing on the press that opened the mode.
            if (_armTriggerEdges)
            {
                _armTriggerEdges = false;
                _prevTrigger = trigger;
                _prevSecondary = secondary;
                _prevPrimary = primary;
                return;
            }

            var probe = HandRay.Cast(_toolHand, _aimMask, _rayDistance);

            // Show the points BEFORE the gate check, so the player can see what they are
            // aiming at while the menu lockout runs.
            RefreshMarkers(system, probe);

            int hovered = probe.Blocked
                ? -1
                : _markers.Raycast(probe.Ray, _rayDistance, MarkerMask);

            // Tint the marker under the ray. Done AFTER the raycast, since which one is
            // hovered is not known until then — and a bead the player cannot tell apart
            // from its neighbours is unaimable at VR distances.
            _markers.SetHovered(hovered);

            // Highlight the PANEL itself, not just the beads. Without this, aiming at a
            // ceiling gives no feedback at all — and since pointing at it is the only way
            // to delete it, the player cannot tell whether they are on it before pressing
            // B/Y. The marker highlight above says nothing about the body.
            var aimedSurface = hovered >= 0 ? null : probe.Get<CeilingSurface>();
            HighlightSurface(aimedSurface);

            ReportAim(probe, hovered, aimedSurface);

            PublishCursor(probe, hovered);

            if (InputGate.Blocked)
            {
                // Still record the state, so a held trigger is consumed rather than
                // firing the moment the gate opens.
                _prevTrigger = trigger;
                _prevSecondary = secondary;
                _prevPrimary = primary;
                return;
            }

            // A muted ray (hand touching something, or aiming at the menu) must not act:
            // its hits report whatever is behind, which would drop a contour point on the
            // wrong wall.
            if (!probe.Blocked)
            {
                if (VertexDragEnabled) HandleDrag(trigger, hovered);
                HandleTrigger(system, trigger, hovered);
                HandlePrimary(system, primary);
                HandleSecondary(system, secondary, probe);
            }

            _prevTrigger = trigger;
            _prevSecondary = secondary;
            _prevPrimary = primary;
        }

        // --- Markers -----------------------------------------------------------------

        /// <summary>
        /// Put a bead on every wall top in range, plus every vertex of the panel the ray
        /// is on. Rebuilt every frame: walls move, and a cached list would show beads
        /// where the wall no longer is.
        /// </summary>
        private void RefreshMarkers(CeilingSystem system, HandRayResult probe)
        {
            _markers.Begin();
            _markerRefs.Clear();

            if (probe.Blocked)
            {
                _markers.End();

                // The BEADS are hidden while the ray is muted — they are aiming targets
                // and the hand is not aiming. The OUTLINE is not: the contour still
                // exists, its points are still anchored to walls that may still be
                // moving, and freezing it where the walls used to be is worse than not
                // drawing it at all. Reaching for the menu should not strand the preview.
                UpdatePreview();
                return;
            }

            Vector3 eye = HandRay.Transform(_toolHand).position;
            float rangeSqr = _markerRange > 0f ? _markerRange * _markerRange : float.MaxValue;

            // Wall tops — the points a contour is drawn through.
            var walls = WallTag.All;
            for (int i = 0; i < walls.Count; i++)
            {
                var w = walls[i];
                if (w == null || !w.isActiveAndEnabled) continue;

                for (int c = 0; c < WallTopPoints.CornerCount; c++)
                {
                    Vector3 p = WallTopPoints.TopWorld(w, c);
                    if ((p - eye).sqrMagnitude > rangeSqr) continue;

                    // TOO CLOSE TO A BEAD ALREADY SHOWN: one bead, not two. The bead keeps
                    // the first wall it was put down for, so no MarkerRef is added — a tap
                    // on it adds that wall's point, and HandleTrigger's merge would fold the
                    // other one into it anyway.
                    _markers.Add(p, IsInContour(w, c, p), BeadMergeDistance, out bool merged);
                    if (!merged) _markerRefs.Add(new MarkerRef(w, c));
                }
            }

            // Vertices of the panel under the ray — only that one, so a room full of
            // ceilings does not bury the wall tops under its own beads.
            //
            // A FINISHED PANEL'S VERTICES SIT ON THE WALL TOPS BY DEFINITION, so these
            // beads land exactly on top of the ones added above and the ray would pick
            // whichever happened to be marginally nearer — making "grab a vertex"
            // unreliable in the one place it matters. Suppressing the wall-top bead where
            // a vertex already is settles it: on an existing panel the vertex wins, which
            // is what the player is reaching for. The wall top is still reachable
            // everywhere the panel does not already use it.
            if (VertexDragEnabled && _contour.Count == 0)
            {
                var surface = _dragSurface != null ? _dragSurface : probe.Get<CeilingSurface>();
                if (surface != null && surface.isActiveAndEnabled)
                {
                    for (int v = 0; v < surface.VertexCount; v++)
                    {
                        if (!surface.TryGetVertexWorld(v, out Vector3 p)) continue;

                        DropWallTopAt(p);

                        bool dragging = surface == _dragSurface && v == _dragIndex;
                        _markers.Add(p, chosen: dragging);
                        _markerRefs.Add(new MarkerRef(surface, v));
                    }
                }
            }

            _markers.End();

            // Push the new positions into the physics scene before anything raycasts
            // them — Auto Sync Transforms is off project-wide.
            _markers.SyncForRaycast();

            UpdatePreview();
        }

        /// <summary>
        /// Remove the wall-top bead sitting where a panel vertex is about to be drawn, so
        /// the two do not compete for the same ray hit.
        ///
        /// Keeps _markerRefs in step with the pool's swap-remove: both lists are indexed
        /// by the same marker number, and a mismatch would hand the player a wall top when
        /// they grabbed a vertex.
        /// </summary>
        private void DropWallTopAt(Vector3 world)
        {
            int at = _markers.IndexAt(world, MergeDistance);
            if (at < 0 || at >= _markerRefs.Count) return;

            // Only ever displaces a WALL TOP. Another panel's vertex at the same point is
            // a different object the player may legitimately want.
            if (!_markerRefs[at].IsWallTop) return;

            int moved = _markers.SwapRemoveAt(at);

            if (moved >= 0 && moved < _markerRefs.Count) _markerRefs[at] = _markerRefs[moved];
            _markerRefs.RemoveAt(_markerRefs.Count - 1);
        }

        /// <summary>
        /// Redraw the outline of the contour in progress.
        ///
        /// Every frame rather than on each tap, because the points are anchored to WALL
        /// TOPS: dragging a wall while a contour is half-drawn moves the points that are
        /// already in it, and an outline left where the walls used to be would be worse
        /// than none. The cost is a dozen line segments.
        ///
        /// CeilingPreview itself decides when there is nothing to show (fewer than three
        /// points), so there is no threshold duplicated here.
        /// </summary>
        private void UpdatePreview()
        {
            if (_preview == null) return;

            _previewPoints.Clear();

            for (int i = 0; i < _contour.Count; i++)
            {
                // The resolved position, so the outline sits exactly where the beads do.
                // TryResolve fills the point even when it reports failure (an orphaned
                // anchor holds its last position), which is what should be drawn.
                _contour[i].TryResolve(out Vector3 p);
                _previewPoints.Add(p);
            }

            _preview.Show(_previewPoints);
        }

        /// <summary>
        /// Is this wall top already a point of the contour — the bead's "chosen" state.
        ///
        /// Either it IS a contour point (same wall, same end), or it lies within the tap
        /// merge distance of one, which HandleTrigger would fold into that point. Both
        /// mean the same thing to the player: tapping this bead adds nothing new. Showing
        /// the second case as free would invite a tap that silently does nothing.
        /// </summary>
        private bool IsInContour(WallTag wall, int corner, Vector3 world)
        {
            var data = wall.GetComponent<WallDataTag>();
            int uid = data != null ? data.WallUid : 0;

            if (uid != 0)
                for (int i = 0; i < _contour.Count; i++)
                    if (_contour[i].wallUid == uid && _contour[i].corner == corner)
                        return true;

            return _contour.Count > 0 && FindCoincident(world) >= 0;
        }

        // --- Diagnostics ----------------------------------------------------------------

        private string _lastAimReport;

        /// <summary>
        /// Say what the ray is actually on, once per CHANGE of answer.
        ///
        /// "Nothing happens when I point at the ceiling" has three completely different
        /// causes that look identical in the headset: the ray is muted (hand near an
        /// object, or on the menu), the ray misses (wrong layer mask, or no cooked
        /// collider), or the ray hits something else entirely. Guessing between them costs
        /// a build-and-deploy each time, so the answer is reported instead — the same
        /// argument FloorController.ReportGate makes.
        ///
        /// Rate-limited by CONTENT, not by time: a steady state prints one line and then
        /// stays silent, so the log stays readable while the player sweeps the room.
        /// </summary>
        private void ReportAim(HandRayResult probe, int hovered, CeilingSurface aimed)
        {
            string report;

            if (probe.Blocked)
                report = $"ray muted ({probe.Reason})";
            else if (hovered >= 0)
                report = $"marker {hovered}";
            else if (aimed != null)
                report = $"surface {aimed.SurfaceUid}";
            else if (probe.HasHit)
            {
                var c = probe.Hit.collider;
                report = $"other: '{c.name}' layer={c.gameObject.layer} " +
                         $"(no CeilingSurface in its parents)";
            }
            else
                report = $"nothing (mask={_aimMask.value}, dist={_rayDistance})";

            if (report == _lastAimReport) return;
            _lastAimReport = report;
            Debug.Log($"[Ceiling] aim -> {report}");
        }

        // --- Panel hover ----------------------------------------------------------------

        private CeilingSurface _highlighted;

        /// <summary>
        /// Show the panel under the ray as Hovered, and put the previous one back.
        ///
        /// The panel owns the actual material swap (CeilingSurface.SetHovered), matching
        /// how Modes.Selectable works everywhere else in the game — the controller only
        /// says WHICH panel is under the ray, not what that should look like.
        ///
        /// A hovered MARKER suppresses this (the caller passes null): the bead is the
        /// finer target, and highlighting the whole ceiling behind it would say the press
        /// is about to delete the panel when it is really about to grab a vertex.
        /// </summary>
        private void HighlightSurface(CeilingSurface surface)
        {
            if (_highlighted == surface) return;

            // Null-checked because the previous panel may have just been deleted.
            if (_highlighted != null) _highlighted.SetHovered(false);

            _highlighted = surface;

            if (_highlighted != null) _highlighted.SetHovered(true);
        }

        /// <summary>
        /// Tell the red cursor where this tool is really acting, so the dot and the
        /// action never disagree. Falls back to the plain hit when no marker is hovered.
        /// </summary>
        private void PublishCursor(HandRayResult probe, int hovered)
        {
            if (probe.Blocked) return;

            if (hovered >= 0) HandCursorTarget.Report(_toolHand, _markers.PositionOf(hovered));
            else if (probe.HasHit) HandCursorTarget.Report(_toolHand, probe.Hit.point);
        }

        // --- Drawing -----------------------------------------------------------------

        private void HandleTrigger(CeilingSystem system, bool trigger, int hovered)
        {
            if (!trigger || _prevTrigger) return;       // press edge only
            if (_dragIndex >= 0) return;                // the press started a drag
            if (hovered < 0 || hovered >= _markerRefs.Count) return;

            var reference = _markerRefs[hovered];
            if (!reference.IsWallTop) return;           // a vertex press is a drag, handled elsewhere

            int uid = CeilingAnchor.EnsureUid(reference.Wall);
            if (uid == 0) return;

            // The same wall corner twice is a mis-tap, not a zero-length edge.
            for (int i = 0; i < _contour.Count; i++)
                if (_contour[i].wallUid == uid && _contour[i].corner == reference.Corner)
                {
                    Debug.Log("[Ceiling] that point is already in the contour.");
                    return;
                }

            Vector3 world = WallTopPoints.TopWorld(reference.Wall, reference.Corner);

            // TWO WALLS MEETING AT A CORNER ARE ONE POINT, NOT TWO.
            //
            // Every wall carries its own top point at each end, so at a room corner two
            // walls contribute two anchors a few millimetres apart — and at a T-junction,
            // three. Taken literally that gives the mesh a sliver triangle per corner:
            // invisible, but real geometry with a real (and near-degenerate) collider.
            //
            // The player also cannot tell them apart — the beads overlap on screen — so
            // which of the two got tapped would be pure luck, and tapping "the other one"
            // to fix a mistake would silently add a second point on top of the first.
            //
            // So a tap near a point already in the contour is folded into it. The FIRST
            // anchor wins and keeps its own wall binding, which matters: it means the
            // corner follows one specific wall rather than flickering between two that
            // may later be dragged apart.
            int merged = FindCoincident(world);
            if (merged >= 0)
            {
                Debug.Log($"[Ceiling] wall {uid} corner {reference.Corner} coincides with " +
                          $"contour point {merged + 1} (wall {_contour[merged].wallUid}) — merged.");
                return;
            }

            _contour.Add(new CeilingAnchor(uid, reference.Corner, world));

            Debug.Log($"[Ceiling] contour point {_contour.Count} " +
                      $"(wall {uid}, corner {reference.Corner}).");

            InputGate.Trigger();
        }

        /// <summary>
        /// Index of the contour point already at this world position, or -1.
        ///
        /// Compared in WORLD space against the point as last resolved, not against the
        /// wall's local coordinates — two different walls have no common local frame, and
        /// coinciding is a fact about where they are, not about how they are parameterised.
        ///
        /// The tolerance is the same order as WallJointRegistry.BreakDistance's reasoning:
        /// generous enough to survive the sub-millimetre drift of a stretch and the
        /// centimetre-scale correction WeldAll applies, tight enough that two genuinely
        /// distinct corners of a small room are never confused.
        /// </summary>
        private int FindCoincident(Vector3 world)
        {
            float tolSqr = MergeDistance * MergeDistance;

            for (int i = 0; i < _contour.Count; i++)
            {
                _contour[i].TryResolve(out Vector3 p);
                if ((p - world).sqrMagnitude <= tolSqr) return i;
            }
            return -1;
        }

        // --- A button ------------------------------------------------------------------

        /// <summary>
        /// A / X builds the mesh from the contour drawn so far.
        ///
        /// Closing by tapping the first bead again was the original plan and is gone: at a
        /// room corner that bead is one of two or three overlapping ones (see the merge
        /// note in HandleTrigger), so "tap the first point" is a shot the player cannot
        /// reliably take. An explicit button always means the same thing, and leaves the
        /// trigger doing exactly one job.
        /// </summary>
        private void HandlePrimary(CeilingSystem system, bool primary)
        {
            if (!primary || _prevPrimary) return;   // press edge only

            if (_contour.Count == 0)
            {
                Debug.Log("[Ceiling] A pressed with no contour — tap wall tops first.");
                return;
            }

            CloseContour(system);
            InputGate.Trigger();
        }

        /// <summary>Finish the ring and build the panel. Routed through undo.</summary>
        public void CloseContour(CeilingSystem system = null)
        {
            system ??= GameContext.Get<CeilingSystem>();
            if (system == null) return;

            if (_contour.Count < CeilingMeshBuilder.MinPoints)
            {
                Debug.LogWarning($"[Ceiling] need at least {CeilingMeshBuilder.MinPoints} " +
                                 $"points to close a ceiling; have {_contour.Count}.");
                return;
            }

            var cmd = new CreateCeilingCommand(system, _contour);

            var undo = GameContext.Get<UndoManager>();
            if (undo != null) undo.Execute(cmd); else cmd.Execute();

            Debug.Log($"[Ceiling] closed a contour of {_contour.Count} points.");
            _contour.Clear();

            // Cleared here, not left to the next RefreshMarkers: these are also reached
            // from the menu buttons, which run outside the Update path entirely.
            _preview?.Hide();
        }

        /// <summary>Throw away the ring in progress.</summary>
        public void CancelContour()
        {
            if (_contour.Count == 0) return;
            Debug.Log($"[Ceiling] cancelled a contour of {_contour.Count} points.");
            _contour.Clear();
            _preview?.Hide();
        }

        // --- Vertex drag --------------------------------------------------------------

        private void HandleDrag(bool trigger, int hovered)
        {
            Transform hand = HandRay.Transform(_toolHand);
            if (hand == null) return;

            // Start: a press that landed on a ceiling vertex, with no contour in progress.
            if (trigger && !_prevTrigger && _dragIndex < 0 && _contour.Count == 0 &&
                hovered >= 0 && hovered < _markerRefs.Count)
            {
                var reference = _markerRefs[hovered];
                if (!reference.IsWallTop && reference.Surface != null)
                {
                    _dragSurface = reference.Surface;
                    _dragIndex = reference.VertexIndex;
                    _dragStartOffset = _dragSurface.GetVertexOffset(_dragIndex);
                    _dragStartHandY = hand.position.y;

                    // The panel being edited wears the SELECTED material for as long as
                    // the drag lasts — otherwise the third slot would never be used, and
                    // there would be nothing to say which panel the vertex belongs to.
                    _dragSurface.SetSelected(true);

                    Debug.Log($"[Ceiling] dragging vertex {_dragIndex} of " +
                              $"surface {_dragSurface.SurfaceUid}.");
                }
                return;
            }

            if (_dragIndex < 0) return;

            // End: the trigger came up.
            if (!trigger)
            {
                EndDrag(commit: true);
                return;
            }

            // Continue: vertical hand movement drives the vertex's Y offset only.
            // Height alone in v1 — moving a vertex in XZ would detach it from the wall
            // top it names, which is the one thing the binding must keep true.
            float dy = (hand.position.y - _dragStartHandY) * _dragGain;

            Vector3 offset = _dragStartOffset;
            offset.y = Mathf.Clamp(_dragStartOffset.y + dy, _minOffsetY, _maxOffsetY);

            _dragSurface.SetVertexOffset(_dragIndex, offset);

            // Cheap rebuild while moving; the collider is cooked by the system's settle
            // timer once the vertex stops.
            _dragSurface.Rebuild(withCollider: false);
        }

        private void EndDrag(bool commit)
        {
            if (_dragIndex < 0 || _dragSurface == null)
            {
                _dragSurface = null;
                _dragIndex = -1;
                return;
            }

            _dragSurface.SetSelected(false);

            Vector3 after = _dragSurface.GetVertexOffset(_dragIndex);

            if (commit && (after - _dragStartOffset).sqrMagnitude > 1e-8f)
            {
                // Recorded, not Executed: the drag has already been applied frame by
                // frame, so re-applying it here would be a no-op at best.
                var cmd = new CeilingVertexHeightCommand(
                    _dragSurface, _dragIndex, _dragStartOffset, after);

                GameContext.Get<UndoManager>()?.Record(cmd);
                _dragSurface.Rebuild(withCollider: true);
            }

            _dragSurface = null;
            _dragIndex = -1;
        }

        // --- Delete -------------------------------------------------------------------

        /// <summary>
        /// Secondary (B/Y): cancel the contour in progress, or delete the panel under the
        /// ray. CancelOrDeleteController has already stood down for this mode, so the
        /// button is entirely ours here.
        /// </summary>
        private void HandleSecondary(CeilingSystem system, bool secondary, HandRayResult probe)
        {
            if (!secondary || _prevSecondary) return;

            if (_contour.Count > 0)
            {
                CancelContour();
                InputGate.Trigger();
                return;
            }

            var surface = probe.Get<CeilingSurface>();
            if (surface == null) return;

            // Forget the highlight BEFORE deleting: the panel is about to be deactivated,
            // and restoring its tint afterwards would both be pointless and leave the
            // tint applied when undo brings it back.
            if (_highlighted == surface) HighlightSurface(null);

            var cmd = new DeleteCeilingCommand(surface);

            var undo = GameContext.Get<UndoManager>();
            if (undo != null) undo.Execute(cmd); else cmd.Execute();

            Debug.Log($"[Ceiling] deleted surface {surface.SurfaceUid}.");
            InputGate.Trigger();
        }

        // --- Refs ----------------------------------------------------------------------

        private ControllerInputListener ToolListener() =>
            _toolHand == HandSide.Left ? _leftListener : _rightListener;

        private void ResolveRefs()
        {
            if (_leftListener == null) _leftListener = ControllerInputListener.For(HandSide.Left);
            if (_rightListener == null) _rightListener = ControllerInputListener.For(HandSide.Right);
        }
    }
}
